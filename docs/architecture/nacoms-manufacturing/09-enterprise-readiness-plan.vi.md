# 09. Kế hoạch đưa hệ thống operator lên chuẩn sản xuất quốc tế

Ngày đánh giá: 2026-12-03. Phạm vi: portal operator (`internal-operator-app`, https://operator.nacoms.com.vn),
ManufacturingService, CommerceService, ContentService và IdentityService phía sau.

Chuẩn đối chiếu:
- **ISA-95 / MES (IEC 62264):** đủ các chức năng điều hành sản xuất (kế hoạch, mua hàng, kho, sản xuất,
  chất lượng, bảo trì, truy xuất).
- **ISO 22000 / FSSC 22000 / BRCGS Food:** an toàn thực phẩm. Cần kiểm soát người được duyệt, truy xuất
  một bước trước/sau, thu hồi và mock recall, kiểm soát tài liệu và hồ sơ.
- **ISO 9001:** hành động khắc phục (CAPA), kiểm soát thay đổi, đánh giá nhà cung cấp.
- **Hồ sơ điện tử kiểu 21 CFR Part 11 / EU GMP Annex 11:** mỗi bản ghi gắn với đúng người đăng nhập.
  Chữ ký điện tử cần xác thực lại và lý do. Nhật ký thay đổi lưu giá trị trước/sau, không sửa được.
- **GS1 / EPCIS 2.0:** trao đổi sự kiện truy xuất.

## Hiện trạng

**Đã đạt:**
- Đủ 13 phân hệ MES, tất cả gọi API thật (kiểm tra trên production ngày 2026-12-03):
  - dự báo, mua hàng, lô, truy xuất FEFO/phả hệ/EPCIS;
  - sản xuất, công thức, tiêu chuẩn, kiểm tra chất lượng, sai lệch, CAPA;
  - bảo trì, phân bổ bán hàng.
- Dữ liệu lưu trên Postgres, có outbox/inbox và saga đơn hàng với commerce.
- Mỗi dịch vụ chạy 2 replica, có PDB, readiness probe, giới hạn bộ nhớ.
- Ảnh container ghim theo digest, secret lưu trong Vault, có OpenTelemetry trace.

**Chưa đạt:** liệt kê theo đợt bên dưới. Mỗi mục ghi bằng chứng và tiêu chí hoàn thành.

## Đợt 1: lỗi chặn (bảo mật và tính toàn vẹn hồ sơ)

| # | Việc | Bằng chứng | Hoàn thành khi |
|---|---|---|---|
| 1.1 | **Người thực hiện lấy từ phiên đăng nhập.** Server ghi đè mọi trường người thực hiện (`Actor`, `ApprovedBy`, `RequestedBy`, `RecordedBy`, `ReceivedBy`, `EvaluatedBy`, `Inspector`, `Technician`, `Operator`…) bằng tên người đăng nhập; giá trị client gửi bị bỏ qua. | UI gửi cứng `"operator"`; `ManufacturingEndpointHelpers.cs` chuyển thẳng `request.Actor`. | Test: client gửi actor giả thì bản ghi vẫn mang tên người đăng nhập; người tạo sai lệch không tự duyệt được. |
| 1.2 | **Phân quyền cho mọi API ghi dữ liệu.** Một bảng trung tâm `ManufacturingWritePermissions` ánh xạ từng route ghi sang một quyền. Route ghi nào thiếu quyền thì test fail. Thêm 9 quyền mới (bảng bên dưới). Một migration của IdentityService thêm quyền vào catalog và gán cho các vai trò. | Chỉ 7 trên 85 route ghi có quyền. | Test duyệt toàn bộ endpoint: mọi POST/PUT/PATCH/DELETE đều có quyền, trừ danh sách miễn trừ ghi rõ lý do. |
| 1.3 | **Consumer manufacturing không làm sập API.** `CommerceOrderConsumer` và `ManufacturingAnalyticsConsumer` dùng `RabbitConsumerTopology.RunUntilStoppedAsync`: lỗi thì thử lại có giãn cách, mất kết nối thì tự nối lại. | `CreateConnection()` nằm ngoài try/catch; host dừng khi RabbitMQ lỗi (giống sự cố commerce ngày 2026-12-03). | Không còn ngoại lệ thoát khỏi `ExecuteAsync`. |
| 1.4 | **Chặn đọc chéo tenant ở `/events/receipts`.** Thêm cột `tenant_key`, ghi tenant khi nhận sự kiện, lọc theo tenant, backfill từ nội dung sự kiện. | `ManufacturingIntegrationStore` không lọc tenant. | Test: tenant A không thấy biên nhận của tenant B. |
| 1.5 | **Bảng đơn vị tính dùng chung chỉ quản trị nền tảng được sửa.** Ghi UOM và quy đổi UOM cần quyền `manufacturing.uom.manage`, chỉ cấp cho Admin. | `MasterDataEndpoints.cs` cho mọi người đăng nhập ghi UOM toàn cục. | Nằm trong test của 1.2. |
| 1.6 | **Bật Postgres RLS (cần kiểm tra trước khi bật).** Kiểm tra policy RLS trên bản sao production, bật `TenantRls__Enabled` cho manufacturing, chạy lại bộ test tenant isolation. Bật theo từng dịch vụ, có cách quay lại (tắt biến). | `TenantRls:Enabled=false` mặc định và không được đặt ở đâu. | Bật trên production, các luồng operator chạy bình thường, log không có lỗi RLS. **Cần người dùng duyệt thời điểm bật.** |

**Quyền mới và vai trò được gán:**

| Quyền | Dùng cho | Gán cho vai trò |
|---|---|---|
| `manufacturing.masterdata.manage` | sản phẩm, vật tư, nhà máy, kho, vị trí | Admin, PlantManager |
| `manufacturing.uom.manage` | UOM, quy đổi UOM (bảng dùng chung) | Admin |
| `manufacturing.inventory.manage` | tạo lô, giữ hàng, nhả giữ hàng, phân bổ | Admin, PlantManager, ProductionPlanner |
| `manufacturing.procurement.manage` | nhà cung cấp, RFQ, báo giá, PO, nhận hàng, chứng chỉ | Admin, PlantManager |
| `manufacturing.procurement.approve` | trạng thái PO, duyệt nhà cung cấp, duyệt vật tư theo nhà cung cấp | Admin, PlantManager |
| `manufacturing.maintenance.manage` | máy, kế hoạch bảo trì, lệnh công việc, dừng máy, hiệu chuẩn | Admin, PlantManager, MaintenanceTechnician |
| `manufacturing.planning.manage` | dự báo, doanh số thực tế, snapshot ML | Admin, PlantManager, ProductionPlanner |
| `manufacturing.recipe.manage` | tạo và nộp công thức | Admin, PlantManager, RecipeManager, ProductionPlanner |
| `manufacturing.production.plan` | tạo, phát hành, hủy lệnh sản xuất | Admin, PlantManager, ProductionPlanner |

Quyết định lô (giải phóng/cách ly), kết luận mẫu, duyệt hoặc đóng sai lệch, đổi trạng thái CAPA và đánh giá
nhà cung cấp dùng quyền có sẵn `manufacturing.quality.approve`: đây là quyết định của bộ phận QA.

**Thứ tự deploy đợt 1:** IdentityService (migration quyền) trước, rồi ManufacturingService. Nếu manufacturing
lên trước thì người dùng bị 403 khi ghi. Sau khi deploy, người dùng operator phải **đăng xuất và đăng nhập
lại** để token có quyền mới.

## Đợt 2: tuân thủ (hồ sơ điện tử, truy xuất, báo cáo)

| # | Việc | Hoàn thành khi |
|---|---|---|
| 2.1 | **Chữ ký điện tử.** Khi giải phóng lô, duyệt sai lệch, duyệt công thức/tiêu chuẩn, đóng CAPA hoặc duyệt nhà cung cấp: yêu cầu xác thực lại (mật khẩu/passkey trong 5 phút), mã lý do và ý nghĩa chữ ký ("Đã duyệt", "Đã kiểm tra"). Lưu chữ ký kèm hash bản ghi. | Không duyệt được nếu chưa xác thực lại; báo cáo hiện người ký, thời điểm, ý nghĩa. |
| 2.2 | **Nhật ký thay đổi đầy đủ.** Interceptor lưu giá trị trước/sau (JSON) và chuỗi hash chống sửa, giống nhật ký của IdentityService. Thêm trang "Nhật ký" trên operator để lọc theo đối tượng, người, thời gian. | Sửa một bản ghi thì thấy giá trị cũ/mới; sửa thẳng database thì chuỗi hash báo lỗi. |
| 2.3 | **Thu hồi và mock recall.** Từ một lô nguyên liệu hoặc thành phẩm: truy một bước trước/sau, liệt kê khách hàng/đơn đã giao, xuất PDF/CSV. Có chế độ diễn tập tính thời gian hoàn thành (mục tiêu dưới 4 giờ). | Báo cáo thu hồi tạo được trong một lần bấm, có nhật ký diễn tập. |
| 2.4 | **Xuất dữ liệu và in.** CSV/PDF cho lô, sản xuất, QC, sai lệch, CAPA, PO. | Mỗi danh sách có nút xuất; file có người xuất và thời điểm. |
| 2.5 | **Phân trang và tìm kiếm phía server.** Bỏ giới hạn cứng 100/20 dòng. | Danh sách trên 1.000 dòng vẫn duyệt được. |
| 2.6 | **Kiểm soát xung đột ghi đồng thời.** Dùng concurrency token (xmin) cho lô, lệnh sản xuất, sai lệch, PO, công thức; trả 409 khi bản ghi đã bị người khác sửa. | Hai người cùng sửa thì người sau nhận thông báo, không ghi đè. |
| 2.7 | **Xác nhận trước thao tác không hoàn tác được** (hủy mẻ, từ chối sai lệch, quyết định lô) và **ẩn menu/nút theo quyền** (`*hhHasPermission`). | Người không có quyền không thấy nút; mọi thao tác hủy/từ chối đều hỏi lại. |
| 2.8 | **Lưu giữ hồ sơ.** Chính sách lưu nhật ký manufacturing và commerce tối thiểu theo vòng đời sản phẩm cộng 1 năm (theo FSSC); không xóa cứng dòng PO/QC (soft delete). | Có job lưu giữ; không còn xóa cứng. |

## Đợt 3: vận hành và chất lượng phần mềm

| # | Việc | Hoàn thành khi |
|---|---|---|
| 3.1 | Unit test cho operator app; bộ e2e khi đã đăng nhập chạy trong CI; test tích hợp chặn deploy lên production. | CI đỏ thì không deploy. |
| 3.2 | Metrics `/metrics` cho manufacturing; cảnh báo (consumer ngừng, outbox tồn đọng, 5xx, độ trễ) gửi Discord. | Có cảnh báo thật khi tắt consumer thử. |
| 3.3 | Health check readiness có kiểm tra database. | `/health/ready` đỏ khi mất database. |
| 3.4 | Outbox manufacturing: claim bằng `SKIP LOCKED`, gửi theo lô, publisher confirm, nhận lại các dòng kẹt ở "Processing". | Hai replica không gửi trùng; dòng kẹt tự xử lý lại. |
| 3.5 | Bật thu hồi token cho manufacturing/commerce; container chạy non-root; HSTS và CSP chặt cho operator. | Quét bảo mật không còn cảnh báo các mục này. |
| 3.6 | Gửi lỗi frontend và web vitals về backend; sửa 26 khóa i18n thiếu và placeholder `{{tenant}}`, `{{evidence}}`. | Không còn chuỗi tiếng Anh/placeholder trên giao diện tiếng Việt. |
| 3.7 | Migration manufacturing và content chạy bằng job trước deploy, không chạy lúc khởi động. | Biến `Persistence__RunMigrationsOnStartup=false` trên production. |

## Trạng thái

| Mục | Trạng thái |
|---|---|
| 1.1–1.5 | Xong (commit cd4081a3). IdentityService đã deploy; ManufacturingService chờ sửa Dockerfile để deploy lại |
| 1.6 | Xong cho manufacturing (2026-12-04): bước A (`TenantRls__Enabled=true`, `Enforce=false`, `CrossTenantVaultRole`) rồi bước B (`Enforce=true`, deploy dep_pG_19RWGi8EYGzxR). Job migration ghi "enforced on 52 tables"; operator vẫn đọc đủ dữ liệu, không có lỗi 42501, job nền lấy được kết nối liên tenant từ Vault. Quay lại: đặt `Enforce=false` và deploy. Commerce và content chưa bật |
| 2.2 | Xong phần backend và trang "Nhật ký thay đổi" (quyền `manufacturing.audit.read`, migration 20261203105501 và 20261203120000) |
<<<<<<< HEAD
| 2.3 | Xong báo cáo thu hồi, CSV, diễn tập thu hồi và trang "Thu hồi sản phẩm" (migration 20261203105743). PDF: nút "In / PDF" trên trang thu hồi tạo bản in A4 (công ty, lô, sản phẩm, thời điểm lập, người in, truy ngược/xuôi, dòng ký tên, số trang) để lưu PDF qua hộp thoại in của trình duyệt, không dùng thư viện PDF phía server; mỗi lần in ghi nhật ký qua `POST /lots/{id}/recall-report/print-log`. Chưa có số liệu "đã giao" vì Manufacturing chưa nhận dữ liệu giao hàng |
=======
| 2.3 | Xong báo cáo thu hồi, CSV, diễn tập thu hồi và trang "Thu hồi sản phẩm" (migration 20261203105743). Xong phần "đã giao": khi operator chuyển đơn sang "shipped", Commerce ghi sự kiện `Commerce.OrderShipped.v1` (khách hàng, địa chỉ giao, ngày giao, dòng SKU/số lượng/ĐVT) vào outbox trong cùng giao dịch; Manufacturing nhận qua hàng đợi `manufacturing.commerce-orders.v1`, tìm lô từ phần hàng đã giữ cho đơn và ghi bảng `manufacturing_lot_shipments` (có tenant_key và RLS, migration 20261204093642). Báo cáo, CSV, trang và bản in (nút "In báo cáo thu hồi", in ra PDF từ trình duyệt) có mục "Đã giao cho khách hàng" và tổng số lượng đã giao so với đã sản xuất. Khi giao, Manufacturing trừ tồn kho trong cùng giao dịch: phần giữ hàng của đơn chuyển "Consumed", số lượng tồn của lô giảm, ghi giao dịch kho "Ship"; nhận lại cùng sự kiện không trừ lần hai; dòng không có phần giữ hàng thì chỉ ghi nhận, không trừ, và ghi cảnh báo. Thứ tự deploy: ManufacturingService trước CommerceService. Chưa có: giao từng phần |
>>>>>>> 7f1d7145 (docs(plan): status of 2.3 shipped data and 2.8 commerce retention)
| 2.7 | Xong (commit a33c27f9): ẩn nút theo quyền, hộp xác nhận cho 15 thao tác không hoàn tác được |
| 2.1 | Xong: chữ ký điện tử cho 9 loại quyết định (lý do + ý nghĩa + đăng nhập trong 5 phút, hash bản ghi), hộp ký và đăng nhập lại trên operator. Chữ ký lưu hai pha (Pending trước quyết định → Signed/Abandoned, job tự động đối soát dòng Pending quá 10 phút theo nhật ký thay đổi; migration 20261204022943). MFA khi ký là tùy chọn `Manufacturing:Signatures:RequireMfa` (mặc định tắt, bật thì trả 428 `signature_mfa_required`) vì 21 CFR 11.200(a) chỉ đòi hai thành phần định danh (tên đăng nhập + mật khẩu), lần đăng nhập lại mới đã đáp ứng |
| 2.4 | Xong: CSV cho lô, lệnh/mẻ sản xuất, kiểm tra chất lượng, sai lệch, CAPA, đơn mua; mỗi lần xuất ghi vào nhật ký. PDF: nút "In / PDF" cạnh mỗi nút xuất CSV in danh sách đang lọc (tải đủ các trang, tối đa 5.000 dòng, có ghi chú khi bị cắt) để lưu PDF qua hộp thoại in; mỗi lần in ghi cùng loại dòng nhật ký "Export" (`format = print`) qua `POST /exports/{list}/print-log`, cùng quyền với CSV |
| 2.5 | Xong: API phân trang 19 danh sách (`page`/`pageSize`/`q`); operator phân trang và tìm kiếm phía server cho lô, lệnh/mẻ sản xuất, sai lệch, CAPA, đơn mua, nhà cung cấp, RFQ, nguyên liệu, sản phẩm, công thức, đặc tính sản phẩm, kiểm tra chất lượng, mẫu. Còn lại: ô chọn (dropdown) vẫn tải tối đa 100 dòng, trang bảo trì |
| 2.6 | Xong: API (`rowVersion`, `If-Match`, 409 `concurrency_conflict`); operator gửi `If-Match` cho các quyết định và sửa đổi trên lô, lệnh/mẻ, sai lệch, CAPA, PO, nhà cung cấp, công thức, đặc tính, mẫu, lệnh bảo trì; khi xung đột hiện thông báo và nút "Tải lại", không ghi đè |
| 2.8 | Xong cho manufacturing: xóa mềm dòng đơn mua và kết quả kiểm nghiệm, job dọn dẹp sau 7 năm, không xóa nhật ký. Xong cho commerce: đơn hàng, dòng đơn, RFQ/báo giá, dòng RFQ, công ty buyer và địa chỉ được xóa mềm (`IsDeleted`/`DeletedAt`/`DeletedBy`, migration 20261204100105); không xóa tùy ý được sổ công nợ (hóa đơn, thanh toán, giảm trừ, điều chỉnh) và nhật ký thay đổi. Job `CommerceRetentionWorker` (chung với việc dọn thông báo/giỏ hàng, một lớp cấu hình `Commerce:Retention`) mỗi 24 giờ xóa hẳn dòng đã xóa mềm quá `Years` (mặc định 7). Sổ công nợ giữ `LedgerYears` (mặc định và tối thiểu 10 năm, theo Luật Kế toán) tính từ ngày chứng từ; sau đó chỉ job này được xóa, trigger của database cũng chặn xóa dòng dưới 10 năm; dòng gắn với một đơn chỉ bị xóa cùng đơn đó (đơn chỉ bị xóa khi mọi dòng công nợ của nó đã quá 10 năm), số dư của công ty được chuyển sang một dòng điều chỉnh. Không xóa đơn có khiếu nại; nhật ký thay đổi không bao giờ bị xóa; mỗi lần xóa ghi một dòng nhật ký `retention.purged`. Trước đây commerce không xóa cứng hồ sơ nào (chỉ dòng giỏ hàng) |
| 3.1 | Unit test operator (30) và kiểm tra khóa dịch chạy trong CI, chặn deploy. Test tích hợp chặn deploy: chờ người dùng duyệt (phiên Speed up) |
| 3.2 | Xong: `/metrics` cho manufacturing (outbox, consumer, chữ ký, xung đột); Prometheus agent thu thập (openship b27e413cf), 5 cảnh báo gửi Discord và API: outbox tồn đọng, outbox bỏ cuộc, consumer mất kết nối, consumer lỗi nhiều, mất mục tiêu thu thập. Chưa có cảnh báo 5xx/độ trễ riêng |
| 3.3 | Readiness kiểm tra database cho manufacturing, content, commerce |
| 3.4 | Xong: claim theo lô `SKIP LOCKED` có lease, publisher confirm, nhận lại dòng kẹt, thử lại tối đa 10 lần rồi `Failed` (migration 20261204011123). Xem và đẩy lại dòng `Failed` theo tenant: `GET /outbox/failed`, `POST /outbox/failed/requeue` (quyền `manufacturing.masterdata.manage`) |
| 3.5 | HSTS/CSP operator xong; container non-root đã có. Thu hồi token: code sẵn sàng, cần bật `Authentication__Revocation__Enabled=true` trên env Openship sau khi áp grant Redis 8c2f74efe |
| 3.6 | Gửi lỗi/vitals về `/api/v1/errors/client-telemetry`; bổ sung khóa dịch, nhãn tab, sửa placeholder |
| 3.7 | Xong: migration manufacturing và content chạy bằng job trước deploy; `Persistence__RunMigrationsOnStartup=false` trên production |
