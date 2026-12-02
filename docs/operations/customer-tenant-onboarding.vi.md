---
title: Onboard và offboard khách hàng ngoài (customer tenant)
type: runbook
area: identity
owner: Vận hành nền tảng His.Hope
status: draft
classification: internal
last_reviewed: 2026-12-02
review_cycle: 6m
---

# Onboard và offboard khách hàng ngoài (customer tenant)

**Status:** nháp 2026-12-02, chưa chạy với khách hàng thật nào. Hai tenant `customer-acme` và `customer-factory-x`
trong `config/conglomerate/customer-tenants.v1.json` chỉ là pilot trên staging ([pilot customer tenant](../runbooks/customer-tenant-pilot.md)).

## 1. Mục đích và phạm vi

Checklist đầu-cuối để đưa **một tổ chức khách hàng bên ngoài** (pháp nhân khác tập đoàn) lên nền tảng His.Hope làm
customer tenant theo [ADR 017](../adr/017-customer-tenant-type.md), chọn tier lưu trữ theo
[ADR 018](../adr/018-tenant-placement-tier.md), cách ly hàng bằng RLS theo [ADR 019](../adr/019-postgres-rls-tenant-isolation.md),
và đưa tenant đó ra khỏi nền tảng khi hết hợp đồng.

Không thuộc phạm vi: tenant nội bộ (`manufacturing`, `tech-vendor`, `nacoms-group`); chuyển một khách đang chạy từ
shared sang dedicated (xem [runbook chuyển tier](../runbooks/tenant-move-shared-to-dedicated.vi.md)); patient-as-tenant
(ADR 017, ngoài phạm vi).

Mỗi lần onboard/offboard là **một hồ sơ** (ticket) chứa: các ô checklist dưới đây đã đánh dấu, người làm và người
duyệt (vai trò, không tên trong repo), thời điểm UTC, link bằng chứng. Thay đổi production ghi thêm vào nhật ký thay
đổi của repo openship (`docs/security/change-log.md`). Hồ sơ này là bằng chứng kiểm toán, được liệt kê trong chỉ mục
bằng chứng của repo openship (`docs/compliance/audit-evidence-index.md`).

Ví dụ trong tài liệu dùng tenant giả `customer-example`, tên miền `example.com`.

## 2. Vai trò

| Vai trò | Việc |
|---|---|
| Kinh doanh / chủ hợp đồng | Hợp đồng, phụ lục SLA, thông tin liên hệ phía khách |
| DPO / Pháp chế | DPA, vai trò bên kiểm soát/bên xử lý, DPIA, chuyển dữ liệu ra nước ngoài |
| Identity (IdentityService/admin-app) | Tenant scope, OIDC client, membership, admin đầu tiên |
| Dữ liệu và database His.Hope | Tier, placement, DB dedicated, RLS, grant Database Access |
| Bảo mật | Kiểm tra cách ly, cổng go-live, pentest |
| Vận hành nền tảng His.Hope | Triển khai cấu hình, backup, giám sát |

Người duyệt mỗi cổng (G1–G3) phải khác người thực hiện.

## 3. Cổng G1: hợp đồng, DPA, Nghị định 13/2023

Không tạo bất kỳ cấu hình nào trước khi G1 xong.

- [ ] Hợp đồng dịch vụ đã ký, có mã hợp đồng nội bộ (ví dụ `cust-example-2027`). Mã này dùng làm `contractId` ở
      mục 5 và trong `reason` của placement.
- [ ] **Vai trò dữ liệu** được Pháp chế xác định và ghi vào hợp đồng/DPA (NĐ 13/2023/NĐ-CP, Đ.2):
      - thông thường khách là **bên kiểm soát dữ liệu cá nhân**, His.Hope là **bên xử lý** dữ liệu của khách
        (người dùng, bệnh nhân, đơn hàng của khách);
      - với dữ liệu tài khoản quản trị và log vận hành do His.Hope tự quyết mục đích, His.Hope có thể là bên kiểm
        soát. Pháp chế quyết định từng trường hợp, không suy ra từ tài liệu kỹ thuật.
- [ ] **DPA** (thoả thuận xử lý dữ liệu) đã ký: mục đích, loại dữ liệu, thời hạn lưu, bên xử lý phụ (nhà cung cấp hạ
      tầng, backup; danh sách hiện hành trong RoPA repo openship `docs/compliance/ropa-dpia-nd13.md` mục 2), thông báo
      vi phạm, trả/xoá dữ liệu khi kết thúc (mục 11).
- [ ] **DPIA** cho khách này: bổ sung hoặc cập nhật hồ sơ DPIA theo RoPA repo openship mục 6 (dữ liệu khách hàng ngoài).
      Bắt buộc khi khách đưa **dữ liệu cá nhân nhạy cảm** (sức khỏe, hồ sơ bệnh án, sinh trắc) hoặc khi dữ liệu nằm/backup
      ngoài Việt Nam.
- [ ] **Nơi lưu dữ liệu (data residency)**: khách nêu yêu cầu (trong nước, vùng cụ thể, cấm sao lưu ra nước ngoài…).
      Ghi vào hồ sơ; giá trị này quyết định tier ở mục 4 và `dataRegion` ở mục 5. Hiện backup off-site của nền tảng
      nằm ở nhà cung cấp tại Mỹ; khách cấm chuyển ra nước ngoài thì **chưa nhận được** cho tới khi có phương án lưu
      trữ đáp ứng (rủi ro R4 trong sổ rủi ro repo openship).
- [ ] Phụ lục bảo mật: RPO/RTO cam kết, kênh báo sự cố của khách, thời hạn thông báo vi phạm (Pháp chế xác nhận 72 giờ).
- [ ] Đầu mối kỹ thuật phía khách: vai trò và hộp thư chung của tổ chức khách (ví dụ `it-admin@customer.example.com`),
      lưu trong ticket, **không** ghi vào repo.

## 4. Cổng G2: chọn tier (shared hay dedicated)

Mặc định là **shared** (một DB chung, cách ly bằng `tenant_key` ở ứng dụng và RLS ở Postgres). Chọn **dedicated**
(DB riêng cho khách, cùng mã nguồn, chỉ khác connection string) khi có **ít nhất một** tiêu chí sau:

| Tiêu chí | Shared | Dedicated |
|---|---|---|
| Hợp đồng yêu cầu ranh giới backup/khôi phục riêng (khôi phục một khách mà không đụng khách khác) | | Bắt buộc |
| Hợp đồng/kiểm toán của khách yêu cầu DB hoặc instance Postgres riêng | | Bắt buộc |
| Data residency khác vùng mặc định của cụm shared | | Bắt buộc (DB đặt ở vùng khách yêu cầu) |
| Khách xử lý dữ liệu sức khỏe quy mô lớn, hoặc yêu cầu xoá dữ liệu trong thời hạn ngắn có chứng nhận | | Khuyến nghị |
| Khối lượng dữ liệu/tải lớn, gây "noisy neighbor" cho khách khác | | Khuyến nghị (Dữ liệu duyệt) |
| Khách nhỏ/vừa, không có yêu cầu riêng | Mặc định | |

Điều kiện tiên quyết theo tier:

- **Shared:** mọi service khách dùng phải đã bật RLS trên production (ADR 019 P2 cho Manufacturing; P3 cho Commerce,
  Content). Kiểm `scripts/ci/check-tenant-rls.ps1 -Strict` không còn lỗ hổng cho các service đó. Chưa đạt thì **không**
  đưa khách ngoài lên shared (quyết định của ADR 019).
- **Dedicated:** chi phí vận hành tăng (mỗi khách thêm DB, migration, backup, diễn tập khôi phục). Bên kinh doanh
  xác nhận phần chi phí trong hợp đồng. RLS vẫn bật trên DB dedicated (ADR 019 §1).

Ghi quyết định vào hồ sơ: tier, service nào dùng dedicated (thường `manufacturing`, có thể `commerce`, `content`),
vùng dữ liệu, người duyệt (Dữ liệu và database + Bảo mật).

## 5. Tạo tenant

### 5.1 Khai báo tenant trong cấu hình conglomerate

Thêm một phần tử vào `customers[]` của `config/conglomerate/customer-tenants.v1.json` (mẫu:
`customer-tenants.v1.example.json`):

```json
{
  "key": "customer-example",
  "displayName": "Example Clinic",
  "tenantClass": "customer",
  "operatorHome": "tech-vendor",
  "accountKey": "customer-example-account",
  "accountDisplayName": "Example Clinic production account",
  "environmentKey": "production",
  "environmentDisplayName": "Production",
  "contractId": "cust-example-2027",
  "dataRegion": "vn-hn",
  "portalClients": [
    { "clientId": "customer-example-portal", "portalClass": "customer_operator", "displayName": "Example Admin Portal" },
    { "clientId": "customer-example-app", "portalClass": "end_user", "displayName": "Example App" }
  ]
}
```

Quy tắc:

- `key` dạng `customer-{slug}`, chữ thường, không đổi suốt vòng đời (là giá trị `tenant_key` trong mọi bảng và
  `tenant_id` trong token). Một pháp nhân là một tenant; khách có nhiều pháp nhân thì nhiều tenant (ADR 017 §2).
- `operatorHome`: tenant nội bộ chịu trách nhiệm hỗ trợ (`tech-vendor` hoặc `manufacturing`). Nó quyết định cặp
  cross-tenant nào áp dụng.
- `dataRegion`: đúng giá trị đã chốt ở G1. Với dedicated, phải trùng `dataRegion` của placement (mục 7).
- **Không** thêm cặp cross-tenant riêng cho khách. Các cặp theo lớp (`targetClass: customer`) trong
  `crossTenantPolicy` đã đủ: HQ đọc audit/IAM; đơn vị `operatorHome` đọc; ghi chỉ qua JIT tối đa 60 phút. Cặp giữa hai
  khách hàng luôn bị từ chối.

Kiểm cấu hình:

```powershell
./scripts/azure/Seed-ConglomerateTenant.ps1 -ValidateOnly
```

### 5.2 Đưa tenant vào IdentityService

- Trên staging (`ASPNETCORE_ENVIRONMENT=Azure.Staging`), IdentityService đọc `Conglomerate:CustomerTenantsPath` và
  tạo cây `IamScope` (tenant → account → environment dưới organization) lúc khởi động.
- Trên production: IdentityService **không** chạy seed lúc khởi động (dữ liệu seed đi qua EF migration). Tenant tạo qua
  admin API `POST /api/v1/admin/iam/scopes` (chính sách `HumanSuperAdmin`, có audit) hoặc một EF migration seed do
  Identity review. Owner Identity xác nhận cách làm trước lần onboard đầu tiên và cập nhật mục này.
- **Tắt dữ liệu pilot** ở mọi môi trường có khách thật: `Conglomerate:SeedPilotUsers=false`,
  `Conglomerate:SeedPilotMemberships=false`. Tài khoản pilot dùng mật khẩu chung, không được tồn tại cạnh tenant khách.
- `Conglomerate:HqCustomerVisibility` giữ mặc định (không phải `all`) trừ khi quản trị tập đoàn có quyết định khác.

Kiểm: `GET /api/v1/admin/iam/scopes` (tài khoản HQ) thấy `customer-example` với `tenantClass=customer`, đúng
`operatorHome`, scope đang active.

## 6. OIDC client, membership, admin đầu tiên

### 6.1 Client

- Hai client theo `portalClients`: `customer-example-portal` (`customer_operator`, quản trị phía khách) và
  `customer-example-app` (`end_user`). Mỗi client gắn đúng **một** tenant (ADR 016/017). Đăng ký trong
  `oidc-clients.*.json` của môi trường (trường `tenantKey`, `portalClass`, `redirectUris`, `postLogoutRedirectUris`,
  `scopes`) hoặc qua admin-app → Clients.
- Redirect URI chỉ là tên miền đã xác minh của khách hoặc tên miền His.Hope cấp cho khách
  (ví dụ `https://portal.customer.example.com/auth/callback`). Không wildcard, không `http://`.
- Client công khai (SPA, mobile) dùng PKCE, không có secret. Client có secret thì secret lưu Vault, giao cho khách
  qua kênh an toàn, không qua e-mail thường; ghi đường dẫn Vault vào hồ sơ, không ghi giá trị.

### 6.2 Membership và admin đầu tiên

- Người dùng của khách chỉ có claim `tenant_membership = customer-example`; **không** bao giờ có membership tenant nội bộ.
- Nhân viên nội bộ **không** nhận membership của tenant khách để hỗ trợ. Hỗ trợ đọc qua cặp cross-tenant; hỗ trợ ghi
  qua JIT (`POST /api/v1/admin/support-elevations`, duyệt, rồi header `X-Support-Elevation-Id`, tối đa 60 phút).
- Admin đầu tiên của khách: tạo bởi Identity (tài khoản HQ, `?scopeId=` là scope của tenant khách để user mới nhận
  đúng membership), e-mail là hộp thư do khách chỉ định ở G1, **bắt buộc xác nhận e-mail và MFA** trước lần đăng nhập
  đầu. Không đặt mật khẩu hộ và gửi đi; dùng luồng đặt mật khẩu qua e-mail.
- Các user sau do admin của khách tự tạo trong portal `customer_operator`. User tạo bởi admin bị giới hạn tenant tự
  nhận membership của tenant đó (ADR 019 §8, đã có từ 2026-12-02).

Kiểm:

- [ ] Token đăng nhập qua `customer-example-portal` có `tenant_id=customer-example`, `tenant_class=customer`,
      `portal_class=customer_operator`.
- [ ] User của khách đăng nhập qua client của tenant khác (ví dụ `tech-console`) bị từ chối.
- [ ] Admin của khách gọi `/api/v1/admin/iam/**` bị từ chối (403).

## 7. Placement cho tier dedicated

Chỉ khi G2 chọn dedicated. Chi tiết lệnh: [onboard tenant tier dedicated](../runbooks/tenant-placement-dedicated-tier.md).

1. Thêm placement vào `config/conglomerate/tenant-placement.v1.json` với `active: false`:

   ```json
   {
     "tenantKey": "customer-example",
     "tier": "dedicated",
     "dataRegion": "vn-hn",
     "active": false,
     "reason": "cust-example-2027 / ticket <mã ticket>",
     "services": {
       "manufacturing": { "connectionName": "ManufacturingDb_customer_example" }
     }
   }
   ```

2. Tạo DB dedicated ở đúng vùng, áp schema bằng `Provision-TenantPlacementDatabases.ps1`. Migration của DB mới gồm cả
   policy RLS (`EnableTenantRls`), nên DB dedicated cũng fail closed.
3. Tài khoản dịch vụ cho DB mới: Vault dynamic user theo ZT 2.7 của repo openship (provisioner `micro-<short>-postgres`),
   không dùng mật khẩu tĩnh. Connection string chỉ nằm trong Vault/Secret, **không** commit; file
   `tenant-placement.connections.*.json` chỉ dùng mẫu `example.com`.
4. Backup cho DB mới theo RPO/RTO của hợp đồng (`Backup-TenantPlacementDatabases.ps1` hoặc job backup của cụm); diễn tập
   khôi phục một lần trước go-live.
5. Bật routing: `active: true`, `enabled: true` và `TenantPlacement:Enabled=true` của service; khởi động lại service.
   Production dừng khởi động nếu thiếu connection string.

Lưu ý: file `tenant-placement.v1.json` trong repo hiện có `enabled: true` và placement pilot `customer-acme` với `reason`
giữ chỗ (`ticket-XXXX`). Trước khi dùng file này cho khách thật, Dữ liệu và database rà lại toàn bộ entry; mỗi entry
active phải có ticket thật trong `reason`.

## 8. Database Access (người truy cập DB của khách)

Database Access của openship (repo openship `docs/security/db-access-design.md`) cấp quyền theo **DB**, không theo tenant:

- **DB dedicated:** grant trên DB đó tương đương quyền trên dữ liệu của một khách. Áp dụng như DB `secret`: hai người
  duyệt, thời hạn ngắn, che cột, audit. Cột `secret` không đọc được kể cả grant `read-unmasked` (mục 19 của thiết kế).
  Sau khi có DB mới, chạy `db_access_provision.py plan` rồi `apply --confirm` (repo openship) để tạo `<db>_reader`,
  `<db>_writer`, `<db>_cross_tenant` và role Vault; `verify` phải PASS.
- **DB shared:** grant theo tenant (`tenant_key` trên grant, gateway đặt `app.tenant_key` khi mở phiên và chặn người
  dùng tự đặt lại) là thiết kế ADR 019 §7, **chưa có trong gateway** tại 2026-12-02. Cho tới khi có: trên bảng đã bật
  và ép RLS, phiên Database Access không có `app.tenant_key` nên thấy 0 dòng (fail closed); trên bảng chưa bật RLS,
  grant nhìn thấy mọi tenant. Vì vậy grant trên DB shared chỉ cấp khi có sự cố, có break-glass hai người, ghi rõ tenant
  liên quan trong lý do. `<db>_cross_tenant` chỉ dành cho workload, không bao giờ cấp cho người.
- Advisor của console báo `tenant_table_without_rls` cho bảng có `tenant_key` mà thiếu RLS/FORCE/policy. Trước go-live,
  Advisor trên DB của khách (dedicated) hoặc DB shared phải không còn phát hiện này cho các bảng khách dùng.

## 9. Kiểm tra cách ly (trước go-live)

Chạy trên môi trường production của khách với **dữ liệu giả**, dùng hai tenant: `customer-example` và một tenant
thử khác (ví dụ tenant kiểm thử nội bộ). Ghi kết quả từng dòng vào hồ sơ.

| # | Kiểm tra | Kết quả mong đợi |
|---|---|---|
| I1 | Token của `customer-example` đọc tài nguyên theo id của tenant kia (GET/PUT/DELETE) | `404` giống id không tồn tại, không phải `403` (không lộ sự tồn tại) |
| I2 | Cùng token, gửi `X-HisHope-Tenant: <tenant kia>`, `?tenantKey=` hoặc `tenantKey` trong body | Bị từ chối (không có membership); không trả dữ liệu tenant kia |
| I3 | Danh sách (lots, orders, users…) bằng token của khách | Chỉ dữ liệu của `customer-example`; danh sách rỗng khi khách chưa có dữ liệu, không trả dữ liệu tenant khác |
| I4 | Admin `customer_operator` gọi `/api/v1/admin/iam/scopes`, duyệt break-glass, publish policy | `403` |
| I5 | Nhân viên `operatorHome` ghi vào tenant khách không có JIT | `403`; có JIT đã duyệt thì được, có audit `sourceTenant`/`targetTenant`/`elevationId` |
| I6 | Nhân viên tenant nội bộ khác `operatorHome` đọc tenant khách | Bị từ chối |
| I7 | CI: `scripts/ci/check-tenant-rls.ps1 -Strict` cho service khách dùng | Exit 0 |
| I8 | Test tích hợp RLS (`TenantRlsTests` của Manufacturing) trên commit đang chạy | Pass |
| I9 | Trên DB (qua Database Access, grant đọc): `SELECT relname, relrowsecurity, relforcerowsecurity FROM pg_class WHERE relname IN (<bảng có tenant_key>)` | Mọi bảng `true/true`; có policy `tenant_isolation` trong `pg_policies` |
| I10 | Dedicated: dữ liệu khách ghi qua API nằm ở DB dedicated, không có dòng `tenant_key='customer-example'` trong DB shared | Đúng |

Bộ kiểm thử đầy đủ cho đơn vị pentest: [kế hoạch pentest cách ly tenant](../security/tenant-isolation-pentest-plan.vi.md).

## 10. Cổng G3: go-live

Bảo mật duyệt (khác người thực hiện) khi đủ:

- [ ] G1 (hợp đồng, DPA, DPIA, residency) có bằng chứng.
- [ ] G2 tier đã duyệt; với shared, RLS production đạt cho mọi service khách dùng.
- [ ] Mục 5–8 hoàn tất; pilot users/memberships tắt.
- [ ] I1–I10 đạt, có bằng chứng (ảnh chụp/log request, output CI, output truy vấn).
- [ ] Pentest cách ly tenant đã thực hiện ít nhất một lần trên phiên bản tương đương và không còn lỗi critical/high mở
      (lần đầu: bắt buộc trước khách ngoài đầu tiên; các khách sau: khi có thay đổi lớn về tenancy).
- [ ] Backup DB (dedicated) hoặc backup cụm (shared) có lần chạy thành công; diễn tập khôi phục (dedicated) đạt.
- [ ] Cảnh báo, audit (Loki `log_type="db_access"`, audit cross-tenant của IdentityService) thấy được hoạt động của tenant.
- [ ] Nhật ký thay đổi production (repo openship) có dòng go-live.

## 11. Offboarding

Kích hoạt khi hợp đồng chấm dứt, khách yêu cầu, hoặc theo DPA. Thời hạn trả và xoá theo DPA; Pháp chế xác nhận
nghĩa vụ lưu giữ bắt buộc (ví dụ hồ sơ bệnh án, chứng từ kế toán) trước khi xoá.

1. **Đóng băng:** vô hiệu hoá đăng nhập của khách (khoá user của tenant, `POST /api/v1/admin/iam/scopes/{id}/deactivate`
   cho scope tenant), thu hồi phiên và refresh token đang có. Thu hồi mọi JIT/support elevation đang mở cho tenant
   (`POST /api/v1/admin/support-elevations/{id}/revoke`).
2. **Xuất dữ liệu trả khách:** xuất theo `tenant_key` (cùng cách xuất ở [runbook chuyển tier](../runbooks/tenant-move-shared-to-dedicated.vi.md)
   mục 5), định dạng thoả thuận (CSV/JSON hoặc dump với DB dedicated). Gói xuất mã hoá (ví dụ `age` với khoá công khai
   khách cung cấp), kèm SHA-256; giao qua kênh đã thoả thuận; khách xác nhận đã nhận.
3. **Xoá dữ liệu:**
   - Dedicated: backup cuối (nếu DPA yêu cầu lưu), rồi `DROP DATABASE` sau khi Pháp chế ký; xoá connection string,
     placement entry (`active: false` rồi xoá), role Vault và role Postgres của DB đó (`db_access_provision.py`).
   - Shared: xoá các dòng `tenant_key = 'customer-example'` theo thứ tự khoá ngoại (cùng thủ tục mục 10 của runbook
     chuyển tier), có đếm trước/sau.
   - Backup: dữ liệu còn trong backup tới khi hết hạn giữ bản theo lịch backup; ghi rõ ngày hết hạn cuối cùng vào biên
     bản gửi khách. Log WORM giữ theo chính sách log, không xoá chọn lọc.
4. **Thu hồi khoá và secret:** xoá/vô hiệu hoá OIDC client của khách (và secret trong Vault nếu có), API key/token đã
   cấp, webhook, chứng chỉ client; xoá cấu hình ra khỏi `customer-tenants.v1.json` (giữ lịch sử git), cập nhật
   `oidc-clients.*.json`.
5. **Bằng chứng:** biên bản offboarding gồm: danh sách bảng và số dòng trước/sau xoá, SHA-256 gói xuất, xác nhận nhận
   dữ liệu của khách, thời điểm xoá DB/dòng, ngày hết hạn backup cuối, người làm/người duyệt (vai trò). Lưu trong hồ sơ
   ticket; dòng tóm tắt vào nhật ký thay đổi production; cập nhật RoPA (ngừng hoạt động xử lý của khách).

## 12. Rollback

- Trước G3: xoá entry khách khỏi cấu hình, deactivate scope, xoá client; DB dedicated rỗng có thể drop.
- Sau go-live phát hiện lỗi cách ly: deactivate scope tenant (chặn đăng nhập), xử lý như sự cố bảo mật (sổ tay
  [ứng phó sự cố bảo mật](security-incident-response.md)), thông báo khách theo DPA.

## Liên quan

- [ADR 017](../adr/017-customer-tenant-type.md), [ADR 018](../adr/018-tenant-placement-tier.md), [ADR 019](../adr/019-postgres-rls-tenant-isolation.md)
- [Pilot customer tenant](../runbooks/customer-tenant-pilot.md), [onboard tenant tier dedicated](../runbooks/tenant-placement-dedicated-tier.md)
- [Chuyển khách từ shared sang dedicated](../runbooks/tenant-move-shared-to-dedicated.vi.md)
- [Kế hoạch pentest cách ly tenant](../security/tenant-isolation-pentest-plan.vi.md)
- Repo openship: `docs/compliance/ropa-dpia-nd13.md` (mục 6), `docs/compliance/audit-evidence-index.md`,
  `docs/security/db-access-design.md` (mục 18–19)
