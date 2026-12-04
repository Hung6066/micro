# Công ty buyer (BuyerOrganization) — thiết kế

Trạng thái: **đang triển khai** — bước 1–6 đã có mã (mục 16); cập nhật 2026-12-04 theo trả lời của chủ sản phẩm (mục 13). Phạm vi: CommerceService, IdentityService, manufacturing-buyer-app, internal-operator-app.

## 1. Vấn đề

Hiện nay mỗi buyer là **một tài khoản lẻ** trong tenant dùng chung `manufacturing`:

- Đơn, RFQ, giỏ hàng gắn với `BuyerUserId` (`CommercePersistence.cs`, bảng `commerce_orders`, `commerce_rfqs`, `commerce_carts`).
- `CompanyName`, MST, địa chỉ công ty nằm trên hồ sơ cá nhân (`commerce_profiles`). Hai người cùng công ty là hai "khách hàng" khác nhau.
- Hạng giá gắn với người, không gắn với hợp đồng của công ty.
- Không có vai trò trong công ty (người đặt hàng, người duyệt, quản trị), không có phê duyệt, hạn mức tín dụng hay điều khoản thanh toán.

Mục tiêu: một **công ty buyer** là đơn vị thương mại (giá, công nợ, hóa đơn, địa chỉ); **người dùng** là thành viên của công ty với vai trò xác định quyền.

## 2. Quyết định chính

| # | Quyết định | Lý do |
|---|---|---|
| D1 | **CommerceService sở hữu công ty buyer**; IdentityService chỉ sở hữu tài khoản đăng nhập. | Công ty là dữ liệu thương mại (MST, giá, công nợ). Identity không cần biết, và tránh đưa logic bán hàng vào dịch vụ đăng nhập. |
| D2 | **Giữ một tenant** (`manufacturing`) cho mọi buyer; công ty là phạm vi dữ liệu *bên trong* tenant. | Tenant trong Identity là đơn vị kinh doanh của Nacoms (client, portal, RLS). Mỗi buyer một tenant sẽ nhân cấu hình client/portal/RLS theo số khách hàng. |
| D3 | **Không đưa công ty vào token.** Commerce tra cứu thành viên mỗi request (cache ngắn, ≤ 60 giây, xóa khi thay đổi). | Gỡ thành viên hay khóa công ty có hiệu lực ngay, không chờ token hết hạn (refresh token sống 7 ngày). |
| D4 | **Một người có thể thuộc nhiều công ty** ngay từ đầu (đại lý mua hộ nhiều khách). Mỗi request buyer mang **công ty đang làm việc** trong header `X-Buyer-Organization`; người chỉ thuộc một công ty thì không cần gửi. Giỏ hàng tách theo (người, công ty). | Chủ sản phẩm xác nhận có đại lý mua cho nhiều khách. Chọn công ty theo request (không theo phiên) để hai tab mở hai công ty không lẫn đơn. |
| D5 | Cách ly giữa các công ty bằng **điều kiện `OrganizationId` trong truy vấn + test bắt buộc**, không bằng RLS. | RLS hiện tách theo tenant (`app.tenant_key`). Thêm khóa thứ hai vào policy làm phức tạp role DB; Commerce đã có lớp guard và test cách ly có thể mở rộng. |
| D6 | **Bật dần bằng cờ** `Commerce:Organizations:Enabled` (mặc định `false`). Khi tắt, mọi luồng chạy như hiện nay. | Deploy tự động qua CI; cờ cho phép đưa mã lên trước, chuyển dữ liệu, rồi mới bật. |

## 3. Mô hình dữ liệu (CommerceService)

Mọi bảng mới có `TenantKey` (RLS policy như các bảng khác) và ghi audit vào `commerce_audit_events`.

### `commerce_buyer_organizations`
| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Id` | uuid | |
| `TenantKey` | varchar(100) | |
| `Code` | varchar(30) | mã khách hàng nội bộ, duy nhất trong tenant (vd `KH-000123`), dùng để khớp ERP |
| `LegalName` | varchar(300) | tên pháp nhân trên hóa đơn |
| `TaxCode` | varchar(20) | MST; duy nhất trong tenant khi có |
| `Status` | varchar(20) | `pending` → `active` → `suspended` / `closed` |
| `PriceTier` | varchar(30) | chuyển từ hồ sơ cá nhân sang công ty |
| `PaymentTerms` | varchar(20) | `prepaid`, `cod`, `net15`, `net30`, `net60` |
| `CreditLimit` | numeric(18,4) null | null = không giới hạn (chỉ cho `prepaid`/`cod`) |
| `Currency` | char(3) | mặc định theo `Commerce:Pricing:Currency` |
| `ApprovalThreshold` | numeric(18,4) null | đơn lớn hơn mức này cần duyệt (mục 6) |
| `SecondApprovalThreshold` | numeric(18,4) null | đơn lớn hơn mức này cần thêm người duyệt thứ hai |
| `ErpCustomerCode` | varchar(50) null | mã khách hàng bên ERP |
| `CreatedAt`, `UpdatedAt` | timestamptz | |
| `xmin` | | concurrency token (operator sửa hạn mức/giá cùng lúc) |

Chỉ mục: `(TenantKey, Code)` unique, `(TenantKey, TaxCode)` unique có điều kiện `TaxCode <> ''`, `(TenantKey, Status)`.

### `commerce_buyer_addresses`
`Id`, `TenantKey`, `OrganizationId`, `Kind` (`billing` | `shipping`), `Label` (vd "Kho Bình Dương"), `Recipient`, `Phone`, `Line`, `Ward`, `Province`, `IsDefault`, `Active`. Một địa chỉ `billing` mặc định bắt buộc trước khi công ty `active` (in trên hóa đơn). Địa chỉ không xóa cứng (đơn cũ tham chiếu), chỉ `Active = false`.

### `commerce_buyer_members`
`TenantKey`, `OrganizationId`, `UserId` (sub của Identity), `Role`, `SpendingLimit` numeric null, `Status` (`invited` | `active` | `removed`), `InvitedBy`, `JoinedAt`, `RemovedAt`.
Khóa: `(TenantKey, OrganizationId, UserId)` unique với `Status <> 'removed'`; chỉ mục `(TenantKey, UserId)` để liệt kê các công ty của một người (D4).

### `commerce_buyer_invitations`
`Id`, `TenantKey`, `OrganizationId`, `Email`, `Role`, `TokenHash` (SHA-256, không lưu token thô), `ExpiresAt` (7 ngày), `Status` (`pending` | `accepted` | `revoked` | `expired`), `InvitedBy`, `AcceptedUserId`.

### Thay đổi bảng hiện có

| Bảng | Cột thêm | Ghi chú |
|---|---|---|
| `commerce_orders` | `OrganizationId` uuid null, `PlacedBy`, `ShippingAddressId` uuid null, `ApprovalStatus` (`not_required` / `pending` / `approved` / `rejected`), `ApprovedBy`, `ApprovedAt` | `DeliveryAddress` hiện có giữ làm bản chụp địa chỉ |
| `commerce_rfqs` | `OrganizationId` uuid null | |
| `commerce_carts` | `OrganizationId` uuid null | khóa giỏ thành (TenantKey, UserId, OrganizationId) — đại lý có giỏ riêng cho từng khách |
| `commerce_profiles` | — | `CompanyName`, `TaxCode`, `CompanyAddress`, `PriceTier` thành **chỉ đọc** khi bật cờ; nguồn đúng là công ty |

Chỉ mục mới: `commerce_orders (TenantKey, OrganizationId, CreatedAt)`, `commerce_rfqs (TenantKey, OrganizationId, CreatedAt)`.

## 4. Vai trò và quyền trong công ty

| Hành động | admin | approver | purchaser | viewer |
|---|:-:|:-:|:-:|:-:|
| Xem catalog, giá của công ty | ✓ | ✓ | ✓ | ✓ |
| Xem mọi đơn / RFQ của công ty | ✓ | ✓ | ✓¹ | ✓ |
| Tạo giỏ, đặt đơn, gửi RFQ | ✓ | ✓ | ✓ | |
| Chấp nhận / từ chối báo giá | ✓ | ✓ | ✓² | |
| Duyệt / từ chối đơn chờ duyệt | ✓ | ✓ | | |
| Quản lý địa chỉ giao | ✓ | | | |
| Mời / gỡ thành viên, đổi vai trò, đặt hạn mức chi tiêu | ✓ | | | |
| Xem công nợ, hạn mức tín dụng | ✓ | ✓ | | |

¹ Cấu hình được: purchaser chỉ xem đơn của mình (`Commerce:Organizations:PurchaserSeesOwnOnly`).
² Chỉ báo giá do chính người đó yêu cầu, và tổng không vượt `SpendingLimit` của họ.

Những gì **chỉ operator Nacoms** làm được (permission hiện có `commerce.orders.update`, thêm `commerce.customers.manage`): tạo/kích hoạt/khóa công ty, đổi hạng giá, điều khoản thanh toán, hạn mức tín dụng, ngưỡng duyệt, mã ERP.

Kiểm tra quyền nằm trong một dịch vụ duy nhất `ICommerceBuyerContext`, không rải ở từng endpoint.

`ICommerceBuyerContext.ResolveAsync(tenant, user, requestedOrganizationId)` trả về: công ty đang làm việc, vai trò của người đó trong công ty ấy, hạn mức chi tiêu, trạng thái công ty. Không có header: dùng công ty duy nhất của người đó; thuộc nhiều công ty mà không gửi header → `400 organization_required`; gửi công ty mà người đó không phải thành viên → `404` (giống id không tồn tại). Mọi endpoint buyer gọi nó; công ty `suspended`/`closed` → chỉ đọc, không đặt đơn.

## 5. Luồng đăng ký và mời thành viên

### 5.1 Operator tạo công ty (luồng chính ban đầu)
1. Operator mở **Khách hàng B2B → Tạo công ty**, nhập pháp nhân, MST, địa chỉ xuất hóa đơn, điều khoản, hạn mức, hạng giá, email người quản trị.
2. Commerce tạo công ty `active` và một lời mời vai trò `admin`.
3. Commerce gọi Identity để **cấp tài khoản** (5.4); người quản trị nhận email đặt mật khẩu.

### 5.2 Quản trị công ty mời đồng nghiệp
1. Buyer admin vào **Công ty → Thành viên → Mời**, nhập email + vai trò (+ hạn mức chi tiêu).
2. Commerce tạo lời mời, gọi Identity cấp tài khoản (5.4).
3. Người được mời đăng nhập lần đầu → Commerce khớp email đã xác minh trong token với lời mời `pending` → thành viên `active`.

### 5.3 Công ty tự đăng ký (hoãn — chủ sản phẩm không cần ở giai đoạn đầu)
Form công khai trên buyer app (pháp nhân, MST, người liên hệ) → công ty `pending` → operator thẩm định (đối chiếu MST) → `active` + gửi lời mời admin. Có CAPTCHA/rate limit ở gateway; không tạo tài khoản Identity trước khi duyệt.

### 5.4 Endpoint nội bộ mới ở IdentityService
`POST /internal/v1/buyer-accounts` — chỉ cho client dịch vụ (client credentials, scope `identity.buyer-provisioning`, client `commerce-service`), không cho người dùng:
- Vào: `email`, `displayName`, `tenantKey` (phải là tenant của client buyer, cấu hình cứng), `invitationId` (để audit).
- Tìm user theo email đã xác minh; chưa có thì tạo user `end_user`, chưa có mật khẩu, gửi email đặt mật khẩu (dùng luồng reset hiện có).
- Cấp `tenant_membership` cho tenant đó (logic đang có ở `UserEndpoints.cs`, endpoint `PUT /users/{id}/tenant-memberships/{tenantKey}`).
- Không bao giờ cấp vai trò operator/admin; chỉ portal `end_user`.
- Ghi audit Identity. Trả `userId`.

Gỡ thành viên: Commerce đánh dấu `removed` (mất quyền ngay theo D3). Tài khoản Identity giữ nguyên vì người đó có thể còn quyền khác; operator khóa tài khoản trong admin-app khi cần.

## 6. Phê duyệt đơn nhiều cấp

Quy tắc khi đặt đơn (tính trên `TotalAmount` của đơn, cùng tiền tệ với công ty):

1. Người đặt có `SpendingLimit` và đơn vượt mức → cần duyệt.
2. Công ty có `ApprovalThreshold` và đơn vượt mức → cần **1** người duyệt (approver hoặc admin, không phải người đặt).
3. Có `SecondApprovalThreshold` và đơn vượt mức → cần **2** người duyệt khác nhau.

Trạng thái:

```
đặt đơn ──(không cần duyệt)──────────────▶ pending ──▶ confirmed ──▶ shipped
   │
   └──(cần duyệt)──▶ pending_approval ──(đủ người duyệt)──▶ pending
                         │
                         └──(từ chối / hết hạn 7 ngày)──▶ cancelled
```

- **Chưa phát `Commerce.OrderPlaced.v1`** và **chưa giữ tồn kho** khi đơn đang `pending_approval`. Sự kiện được ghi outbox trong cùng transaction với lần duyệt cuối. Như vậy Manufacturing không cần biết về phê duyệt.
- Bảng `commerce_order_approvals` (`OrderId`, `Level`, `ApproverUserId`, `Decision`, `Comment`, `DecidedAt`), mỗi quyết định ghi audit.
- Giá chốt tại lúc đặt (đã có trên dòng đơn); nếu giá danh mục đổi trong lúc chờ duyệt, đơn vẫn theo giá lúc đặt. Hiển thị cảnh báo cho người duyệt nếu đơn chờ quá 72 giờ.
- Thông báo: người duyệt nhận thông báo trong app (bảng `commerce_notifications` hiện có) và email (giai đoạn sau).

## 7. Hạn mức tín dụng và điều khoản thanh toán

- **Dư nợ** và **nợ quá hạn** tính từ sổ công nợ phải thu (mục 7a).
- Khi đặt đơn (hoặc ở lần duyệt cuối phía buyer): nếu `PaymentTerms` là trả sau và `dư nợ + đơn mới > CreditLimit` → đơn **chờ duyệt tín dụng** (`credit_review`), không bị từ chối cứng. Operator có quyền `commerce.credit.approve` duyệt (đơn đi tiếp như bình thường) hoặc từ chối (đơn hủy), kèm lý do, ghi audit. Đơn đang chờ duyệt tín dụng chưa phát `OrderPlaced` và chưa giữ tồn kho, giống chờ duyệt nội bộ của buyer (mục 6).
- Thứ tự khi cả hai đều cần: duyệt nội bộ của công ty buyer trước, duyệt tín dụng của Nacoms sau.
- `prepaid`: đơn chỉ chuyển `confirmed` sau khi thanh toán được capture (luồng `PaymentAuthorized → Captured` hiện có).
- **Không xây ERP.** Commerce giữ một **sổ công nợ phải thu tối giản** (mục 7a) đủ cho kiểm tra hạn mức; kế toán tổng hợp, thuế, sổ cái vẫn ở phần mềm kế toán. Khi có phần mềm kế toán có API, Commerce đồng bộ hai chiều qua `ErpCustomerCode` và dùng số dư lớn hơn giữa hai nguồn.

### 7a. Sổ công nợ phải thu (receivables) trong Commerce

Lý do không xây ERP: ERP gồm kế toán, sổ cái, thuế, lương, tài sản — là sản phẩm riêng, rủi ro pháp lý cao, và thị trường Việt Nam đã có phần mềm kế toán đáp ứng Thông tư 200/133 (MISA, Fast, Bravo, …). Việc của Commerce chỉ là biết **khách còn nợ bao nhiêu** để quyết định cho đặt tiếp.

Bảng `commerce_receivable_entries` (chỉ thêm, không sửa; audit như mục 3):
| Cột | Ghi chú |
|---|---|
| `Id`, `TenantKey`, `OrganizationId` | |
| `Kind` | `invoice` (ghi nợ khi đơn được giao/xuất hóa đơn), `payment` (ghi có), `credit_note` (giảm nợ khi trả hàng/điều chỉnh), `adjustment` |
| `OrderId` null, `Reference` | số hóa đơn, mã giao dịch ngân hàng |
| `Amount` | dương = tăng nợ, âm = giảm nợ |
| `Currency`, `OccurredAt`, `DueAt` | `DueAt` = ngày hóa đơn + kỳ hạn `netNN` |
| `RecordedBy`, `Source` | `system` (giao hàng, PaymentCaptured), `operator` (ghi tay có quyền `commerce.receivables.record`), `accounting_sync` |

- **Dư nợ** = tổng `Amount` của công ty + đơn đã đặt chưa ghi hóa đơn (`pending`/`confirmed`/`shipped`) + đơn đang chờ duyệt.
- **Quá hạn** = bút toán `invoice` có `DueAt` đã qua mà chưa được trừ hết bởi `payment`/`credit_note` (khớp theo FIFO). Công ty có nợ quá hạn → đơn mới luôn vào `credit_review`.
- Ghi nhận thanh toán: tự động từ `PaymentCaptured` (đã có trong saga); chuyển khoản ngân hàng do operator ghi tay hoặc nhập file sao kê (giai đoạn sau).
- Màn hình operator: số dư, tuổi nợ (0–30, 31–60, >60 ngày), lịch sử bút toán; xuất CSV cho kế toán.
- Tích hợp phần mềm kế toán (giai đoạn sau): xuất bút toán `invoice`/`payment` theo `ErpCustomerCode`; nhận số dư đối soát hằng ngày.


## 8. API

### Buyer (portal `end_user`, có thành viên `active`)
| Phương thức | Đường dẫn | Vai trò |
|---|---|---|
| GET | `/commerce/organization` | mọi vai trò (thông tin công ty, vai trò của mình, hạn mức nếu được xem) |
| GET/POST/PUT | `/commerce/organization/addresses[/{id}]` | xem: mọi vai trò; sửa: admin |
| GET | `/commerce/organization/members` | admin |
| POST | `/commerce/organization/invitations` | admin |
| DELETE | `/commerce/organization/invitations/{id}` | admin |
| PUT | `/commerce/organization/members/{userId}` | admin (vai trò, hạn mức chi tiêu) |
| DELETE | `/commerce/organization/members/{userId}` | admin (không tự gỡ admin cuối cùng) |
| GET | `/commerce/orders?scope=organization` | theo bảng mục 4 |
| GET | `/commerce/approvals` | approver, admin |
| POST | `/commerce/orders/{id}/approval` `{decision, comment}` | approver, admin |
| POST | `/commerce/orders` | thêm `shippingAddressId` (thay cho địa chỉ tự do khi bật cờ) |

### Operator
| Phương thức | Đường dẫn | Quyền |
|---|---|---|
| GET | `/commerce/admin/organizations?search&status&page` | `commerce.orders.view` |
| POST | `/commerce/admin/organizations` | `commerce.customers.manage` |
| GET/PUT | `/commerce/admin/organizations/{id}` | xem / `commerce.customers.manage` |
| PUT | `/commerce/admin/organizations/{id}/status` | `commerce.customers.manage` |
| PUT | `/commerce/admin/organizations/{id}/credit` | `commerce.credit.manage` |
| GET | `/commerce/admin/organizations/{id}/members` | `commerce.orders.view` |
| GET | `/commerce/admin/credit-reviews` | `commerce.credit.approve` |
| POST | `/commerce/admin/orders/{id}/credit-review` `{decision, reason}` | `commerce.credit.approve` |
| GET | `/commerce/admin/organizations/{id}/receivables` | `commerce.credit.manage` |
| POST | `/commerce/admin/organizations/{id}/receivables` (ghi thanh toán / điều chỉnh) | `commerce.receivables.record` |

`PUT /commerce/admin/customers/{userId}/price-tier` (đã có) giữ cho chế độ chưa bật cờ; khi bật cờ trả `409 price_tier_on_organization`.

Quyền mới cần thêm vào `HisHopePermissions.Commerce` và seed Identity (qua EF migration, vì IdentityService không chạy migration khi khởi động): `commerce.customers.manage`, `commerce.credit.manage`, `commerce.credit.approve`, `commerce.receivables.record`.

## 9. Giao diện

**Buyer app**
- Menu **Công ty**: thông tin công ty (chỉ đọc với người không phải admin), địa chỉ giao, thành viên & lời mời, công nợ/hạn mức (admin, approver).
- Giỏ hàng: chọn địa chỉ giao từ sổ địa chỉ; hiện "Đơn này cần duyệt bởi …" trước khi gửi nếu vượt ngưỡng.
- **Chờ duyệt**: danh sách cho approver, duyệt/từ chối kèm ghi chú.
- Đơn hàng: lọc "của tôi / của công ty", hiện người đặt, trạng thái duyệt.
- **Bộ chọn công ty** ở thanh trên cùng cho người thuộc nhiều công ty; mọi trang (catalog với giá của công ty đó, giỏ, đơn, RFQ) theo công ty đang chọn. Buyer app gửi `X-Buyer-Organization` qua một interceptor.

**Operator app**
- **Khách hàng B2B** chuyển từ danh sách người sang danh sách công ty: trạng thái, MST, hạng giá, điều khoản, hạn mức, dư nợ, số thành viên.
- Chi tiết công ty: sửa thông tin thương mại (có xác nhận + audit), thành viên, địa chỉ, đơn gần đây, lịch sử thay đổi (từ audit).
- Hàng đợi **Duyệt tín dụng**: đơn `credit_review`, kèm dư nợ, hạn mức, nợ quá hạn của công ty.
- **Công nợ** của từng công ty: số dư, tuổi nợ, ghi nhận thanh toán.

## 10. Chuyển dữ liệu và triển khai

Thứ tự (mỗi bước là một lần deploy độc lập, cờ vẫn tắt cho đến bước 4):

1. **Mô hình + API operator** (cờ tắt): bảng mới, migration, màn hình operator tạo/sửa công ty. Không đổi luồng buyer.
2. **Backfill**: job một lần, chạy lại được (idempotent):
   - **Tự động gộp theo MST** (chuẩn hóa: bỏ khoảng trắng, giữ hậu tố chi nhánh `-NNN` thành công ty riêng). Các hồ sơ cùng MST thành một công ty `active`.
   - Không có MST: gộp theo `CompanyName` đã chuẩn hóa (chữ thường, bỏ dấu, bỏ "công ty", "TNHH", "CP", …) thành công ty trạng thái `pending`; không có cả tên công ty thì mỗi người một công ty `pending`. Operator rà danh sách `pending` (gộp/kích hoạt) — báo cáo backfill liệt kê các nhóm này.
   - Người đầu tiên của mỗi công ty → `admin`; còn lại → `purchaser`.
   - `PriceTier` công ty = hạng cao nhất trong các thành viên, **ghi ra báo cáo** để operator xác nhận (tránh vô tình nâng giá cho cả công ty).
   - Gán `OrganizationId` cho đơn/RFQ cũ theo `BuyerUserId`.
   - Xuất CSV đối soát trước khi bật cờ.
3. **Endpoint Identity** `buyer-accounts` + lời mời (cờ vẫn tắt, chỉ operator dùng).
4. **Bật cờ** cho tenant: đơn/RFQ theo công ty, sổ địa chỉ, hạng giá theo công ty.
5. **Phê duyệt** (cờ con `Commerce:Organizations:Approvals`).
6. **Sổ công nợ + duyệt tín dụng** (cờ con `Commerce:Organizations:Credit`).
7. Hóa đơn điện tử dùng pháp nhân/MST/địa chỉ billing của công ty; đồng bộ ERP theo `ErpCustomerCode`.

Quay lại: tắt cờ → luồng cũ theo `BuyerUserId` vẫn chạy vì các cột cũ không bị xóa.

## 11. Mở rộng sau (không làm ở giai đoạn đầu)
- Chi nhánh có ngân sách riêng (cost center) dưới một công ty mẹ.
- SSO theo công ty (IdP riêng của khách hàng lớn) — cần Identity hỗ trợ nhiều IdP SAML/OIDC theo domain email.
- Bảng giá hợp đồng theo công ty và theo SKU (thay cho 3 hạng cố định).

## 12. Kiểm thử bắt buộc
- Cách ly: thành viên công ty A không đọc/sửa được đơn, RFQ, địa chỉ, thành viên của công ty B (cùng tenant), qua mọi endpoint; id lạ và id của công ty khác trả cùng 404.
- Mỗi ô trong bảng quyền mục 4 có ít nhất một test cho phép và một test từ chối.
- Gỡ thành viên → request tiếp theo bị từ chối (cache bị xóa).
- Nhiều công ty: đại lý thuộc A và B chỉ thấy dữ liệu của công ty trong header; header công ty mình không thuộc → 404; thuộc nhiều công ty mà thiếu header → 400; giỏ hàng của A và B tách nhau; giá theo hạng của công ty đang chọn.
- Phê duyệt: người đặt không tự duyệt; cấp 2 cần hai người khác nhau; `OrderPlaced` chỉ phát một lần sau lần duyệt cuối; từ chối không giữ tồn kho.
- Tín dụng: đơn vượt hạn mức hoặc khi có nợ quá hạn vào `credit_review`; duyệt cần quyền `commerce.credit.approve` và ghi audit; hai đơn đồng thời không cùng lọt qua hạn mức (khóa theo công ty khi tính dư nợ); sổ công nợ chỉ thêm, `PaymentCaptured` ghi có đúng một lần.
- Backfill: chạy hai lần cho cùng kết quả; báo cáo liệt kê mọi trường hợp nâng hạng giá.
- Endpoint Identity: từ chối token người dùng, từ chối tenant khác tenant buyer, không bao giờ cấp portal operator.

## 13. Trả lời của chủ sản phẩm (2026-12-04)

| # | Câu hỏi | Trả lời | Ảnh hưởng thiết kế |
|---|---|---|---|
| 1 | Một người thuộc nhiều công ty? | **Có** (đại lý mua cho nhiều khách) | D4: thành viên nhiều công ty, header `X-Buyer-Organization`, giỏ theo công ty, bộ chọn công ty |
| 2 | Công nợ lấy từ đâu? | Hỏi lại: có nên xây ERP? Sau đó: **đang dùng MISA** | **Không xây ERP.** Sổ công nợ tối giản trong Commerce (mục 7a) để chặn/duyệt đơn; MISA là sổ kế toán chính thức, đồng bộ hai chiều (mục 15) |
| 3 | Vượt hạn mức: giữ cứng hay chờ duyệt? | **Chờ duyệt** | Trạng thái `credit_review`, operator duyệt/từ chối (mục 7) |
| 4 | Buyer hiện có? | **Tự động gộp** | Gộp theo MST, rồi theo tên công ty chuẩn hóa thành `pending` (mục 10) |
| 5 | Form tự đăng ký công khai? | **Không** | Mục 5.3 hoãn; chỉ operator tạo công ty |
| 6 | Khách hàng lẻ thì sao? | (câu hỏi mới) | Mục 14: khách lẻ là tài khoản không thuộc công ty, mua giá lẻ, trả trước/COD, có thể yêu cầu hóa đơn khi đặt |

### Giá trị mặc định đề xuất (chưa có số từ chủ sản phẩm)
- Công ty mới: `PaymentTerms = prepaid`, `CreditLimit = null`, không ngưỡng duyệt — không phát sinh công nợ nên không cần hạn mức.
- Chuyển sang trả sau (`net15/30/60`) bắt buộc operator nhập `CreditLimit` > 0; thiếu thì API từ chối.
- `ApprovalThreshold` / `SecondApprovalThreshold`: để trống; quản trị công ty buyer hoặc operator đặt khi khách yêu cầu.
- Hạn duyệt (nội bộ buyer và tín dụng): 7 ngày, quá hạn thì đơn tự hủy và báo người đặt.

Cần chủ sản phẩm xác nhận các mặc định này trước bước 6 (tín dụng); bước 1–5 không phụ thuộc.

## 14. Khách hàng lẻ (B2C)

Khách lẻ **không phải** công ty buyer. Họ dùng chung buyer app, nhưng mua "cá nhân":

| Khía cạnh | Khách lẻ | Thành viên công ty |
|---|---|---|
| Ngữ cảnh mua | không có công ty (`OrganizationId = null`) | công ty đang chọn |
| Giá | giá lẻ (`standard`), như storefront công khai hiện nay | hạng giá của công ty |
| Thanh toán | trả trước online hoặc **COD**; không công nợ, không hạn mức | theo `PaymentTerms` của công ty |
| Phê duyệt | không | theo ngưỡng của công ty |
| Hóa đơn | tùy chọn khi đặt hàng (bên dưới) | luôn theo pháp nhân/MST/địa chỉ billing của công ty |
| Đơn / RFQ | chỉ thấy của mình (như hiện nay) | theo vai trò trong công ty |

Quy tắc:
- `ICommerceBuyerContext`: người **không** thuộc công ty nào → ngữ cảnh cá nhân. Người thuộc công ty vẫn có thể mua cá nhân: bộ chọn công ty có mục **"Mua cá nhân"** (header `X-Buyer-Organization: personal`). Giỏ hàng cá nhân tách khỏi giỏ của công ty.
- Luồng hiện tại (đơn theo `BuyerUserId`, giá `standard`) **chính là** luồng khách lẻ, nên bật công ty buyer không làm thay đổi trải nghiệm khách lẻ.
- **Yêu cầu xuất hóa đơn** khi đặt đơn cá nhân: tên người mua hoặc tên đơn vị, MST (nếu là đơn vị), địa chỉ, email nhận hóa đơn — lưu bản chụp trên đơn (`InvoiceRequest`). Không yêu cầu → hóa đơn xuất cho "người mua không lấy hóa đơn" theo quy định hóa đơn điện tử hiện hành (kế toán xác nhận cách xuất: từng đơn hay tổng hợp).
- Khách lẻ mua số lượng lớn thường xuyên → operator **tạo công ty và mời** chính tài khoản đó; lịch sử đơn cá nhân giữ nguyên là đơn cá nhân.
- RFQ của khách lẻ vẫn cho phép (báo giá theo số lượng), nhưng chấp nhận báo giá thì thanh toán trước/COD.
- Đặt hàng không cần đăng nhập (guest checkout): **chưa làm** ở giai đoạn này — checkout vẫn yêu cầu tài khoản như hiện nay (giỏ khách vãng lai đã được gộp vào tài khoản sau khi đăng nhập).

Thay đổi dữ liệu thêm: `commerce_orders.InvoiceBuyerName`, `InvoiceTaxCode`, `InvoiceAddress`, `InvoiceEmail` (rỗng = không yêu cầu); `PaymentMethod` (`online`, `cod`, `terms`).

## 15. Tích hợp MISA

Nacoms đang dùng MISA. MISA là **sổ kế toán chính thức**; Commerce không ghi sổ cái. Commerce đẩy chứng từ sang MISA và lấy số dư công nợ về để đối soát.

### 15.1 Hiện trạng (xác nhận 2026-12-04)
- Kế toán dùng **MISA AMIS Kế toán** (cloud) → dùng adapter API ("Kết nối ứng dụng" của AMIS) làm kênh chính; xuất file Excel chỉ là phương án dự phòng.
- Hóa đơn điện tử dùng **MISA meInvoice** (đính chính 2026-12-04; ban đầu ghi nhầm là nhà cung cấp khác).
- Danh mục khách hàng trong AMIS (ảnh chụp màn hình của chủ sản phẩm):
  - **Mã khách hàng thường chính là MST** (vd `0101243150`), nhưng không phải luôn đúng chuẩn (có mã 11 chữ số) → `ErpCustomerCode` là chuỗi tự do, **không** ép theo định dạng MST.
  - Cột "Mã số thuế/CCCD chủ hộ": hộ kinh doanh dùng **CCCD 12 số** làm mã số thuế → Commerce chấp nhận MST 10 số, 10-3 số (chi nhánh) **hoặc** CCCD 12 số (đã sửa `CommerceCustomerWorkflow.IsValidTaxCode`).
  - Cột "Công nợ": số dương là khách còn nợ, **số âm trong ngoặc là khách trả trước/dư có** (vd `(259.200.000)`) → sổ công nợ của Commerce dùng cùng quy ước (dương = nợ, âm = trả trước); khi kiểm tra hạn mức, dư có làm giảm dư nợ.
  - Thao tác "Lập CT bán hàng" và "Thu tiền" trên từng khách tương ứng với hai loại chứng từ Commerce đẩy sang: chứng từ bán hàng và phiếu thu.

**Còn cần xác nhận:** hóa đơn hiện được xuất từ chứng từ bán hàng trong AMIS (AMIS nối với meInvoice), hay xuất tay trên meInvoice. Xem phương án ở mục 15.3.

### 15.1a Khớp công ty buyer với khách hàng AMIS (khi backfill, mục 10)
1. Khớp `TaxCode` của công ty với cột MST/CCCD trong AMIS (lấy danh mục qua API hoặc file xuất).
2. Không có MST: khớp theo tên chuẩn hóa → đưa vào danh sách operator xác nhận, không tự gán.
3. Ghi `ErpCustomerCode` = mã khách hàng AMIS; công ty chưa có trong AMIS thì tạo ở AMIS khi kích hoạt, mã = MST nếu có.
4. Số dư công nợ đầu kỳ của mỗi công ty lấy từ AMIS làm bút toán `adjustment` mở sổ (nguồn `accounting_sync`), để hạn mức tín dụng tính đúng ngay từ ngày bật.

### 15.2 Thiết kế
- Một cổng `IAccountingSync` trong Commerce với hai adapter: `MisaAmisApiSync` (API, kênh chính) và `MisaFileExport` (xuất file Excel đúng mẫu nhập của AMIS, dùng khi API lỗi kéo dài). Chọn bằng cấu hình `Commerce:Accounting:Provider`.
- Chạy **qua outbox** như các sự kiện khác: mỗi bản ghi đồng bộ có khóa idempotent (loại chứng từ + id đơn/bút toán), thử lại có giới hạn, quá hạn vào hàng đợi lỗi để operator xem. Thông tin xác thực MISA để trong Vault.

| Dữ liệu | Chiều | Khi nào | Khóa khớp |
|---|---|---|---|
| Khách hàng (công ty buyer) | Commerce → MISA | tạo/sửa công ty | `ErpCustomerCode` (tạo mới nếu trống, ghi lại mã MISA trả về) |
| Khách lẻ | Commerce → MISA | — | dùng một mã khách hàng chung "Khách lẻ" (cấu hình), trừ khi đơn có yêu cầu hóa đơn |
| Chứng từ bán hàng | Commerce → MISA | đơn giao xong (cùng lúc ghi bút toán `invoice` ở mục 7a) | id đơn |
| Phiếu thu | Commerce → MISA | `PaymentCaptured`, COD được đối tác vận chuyển đối soát, operator ghi nhận chuyển khoản | id bút toán `payment` |
| Hóa đơn điện tử | AMIS xuất từ chứng từ bán hàng qua meInvoice (giai đoạn 1), hoặc Commerce → meInvoice API (giai đoạn 2), mục 15.3 | đơn giao xong | id đơn; lưu số hóa đơn, mã tra cứu, link PDF trên đơn để buyer tải |
| Số dư công nợ | MISA → Commerce | hằng ngày (API nếu có; không thì operator nhập file) | `ErpCustomerCode` |

- **Đối soát**: báo cáo hằng ngày so số dư Commerce và MISA theo từng công ty; lệch quá ngưỡng thì cảnh báo operator. Khi kiểm tra hạn mức, dùng **số dư lớn hơn** của hai nguồn (an toàn hơn).
- Thứ tự triển khai: lấy danh mục khách hàng + số dư từ AMIS (phục vụ backfill và hạn mức) → đẩy khách hàng → đẩy chứng từ bán hàng và phiếu thu → hóa đơn điện tử.

### 15.3 Hóa đơn điện tử (MISA meInvoice)

Vì kế toán và hóa đơn đều ở MISA, chọn theo hai giai đoạn:

**Giai đoạn 1 — AMIS xuất hóa đơn (không tích hợp thêm).** Commerce đẩy chứng từ bán hàng sang AMIS khi đơn giao xong, kèm đúng thông tin người mua: công ty buyer → pháp nhân, MST/CCCD, địa chỉ billing; khách lẻ có yêu cầu → `Invoice*` trên đơn; khách lẻ không yêu cầu → người mua không lấy hóa đơn. Kế toán phát hành hóa đơn từ chứng từ đó như hiện nay. Commerce đọc lại số hóa đơn, ký hiệu, mã tra cứu từ AMIS (nếu API trả) để hiện cho buyer; không đọc được thì buyer tra trên cổng meInvoice bằng mã tra cứu kế toán gửi qua email.

**Giai đoạn 2 — tự phát hành khi số đơn tăng.** Commerce gọi **meInvoice API** (REST/JSON, tài liệu `doc.meinvoice.vn`, môi trường thử `testapp.meinvoice.vn`) để phát hành ngay khi đơn giao xong, rồi đẩy chứng từ kèm số hóa đơn sang AMIS để không xuất trùng.
- Cổng `IEInvoiceProvider` (adapter `MisaMeInvoice`): phát hành, tra cứu trạng thái (đã ký / đã có mã CQT), lấy PDF/XML, hủy/điều chỉnh/thay thế theo quy định.
- Qua outbox, idempotent theo id đơn; số hóa đơn, ký hiệu, mã tra cứu và link PDF lưu trên đơn để buyer tải trong mục Đơn hàng.
- Một nguồn phát hành duy nhất cho mỗi đơn: khi bật giai đoạn 2, đánh dấu chứng từ đẩy sang AMIS là "đã có hóa đơn" để kế toán không phát hành lại.

Chọn giai đoạn bằng `Commerce:EInvoice:Mode` = `accounting` (giai đoạn 1) | `meinvoice` (giai đoạn 2).

## 16. Trạng thái triển khai (2026-12-04)

| Bước | Trạng thái | Mã chính |
|---|---|---|
| 1. Mô hình + quản lý của operator | **Xong** | `CommerceService.Application/Organizations/BuyerOrganizations.cs`, `Infrastructure/Persistence/CommerceOrganizationPersistence.cs`, migration `AddBuyerOrganizations`, `Api/CommerceOrganizationAdminEndpoints.cs`, operator `features/organizations` |
| 2. Backfill | **Xong** | `Infrastructure/Persistence/CommerceOrganizationBackfill.cs`; `POST /commerce/admin/organizations/backfill?dryRun=true` (mặc định chạy thử, trả báo cáo `tierRaised`, `needsReview`); migration `AddOrganizationToOrdersAndRfqs` |
| 3. Endpoint Identity cấp tài khoản + lời mời | **Xong (cần cấu hình mới chạy)** | Identity: `Api/Endpoints/BuyerAccountProvisioningEndpoints.cs` (`POST /api/v1/provisioning/buyer-accounts`), `Application/Security/BuyerProvisioningCallerRule.cs`; đặt lại mật khẩu thành công thì xác nhận e-mail. Commerce: `Api/CommerceBuyerInvitations.cs` (`POST /admin/organizations/{id}/invitations`, `POST /organization/invitations`, `GET /organization/members`). Buyer app: `/account/activate`, `/company`; operator: form mời trên trang Công ty B2B |
| 4. Ngữ cảnh công ty cho buyer | **Xong, sau cờ** `Commerce:Organizations:Enabled` | `Api/CommerceBuyerContext.cs` (header `X-Buyer-Organization`, cache thành viên `MembershipCacheSeconds`, mặc định 30 giây), `Api/CommerceBuyerOrganizationEndpoints.cs` (`GET /me/organizations`, `GET /organization`); đơn/RFQ/giỏ/giá theo công ty; buyer app: bộ chọn công ty, interceptor, chọn địa chỉ từ sổ địa chỉ |
| 5. Phê duyệt | **Xong** (khi cờ bật) | `Application/Organizations/CommerceOrderApprovals.cs` (quy tắc số người duyệt), `Infrastructure/Persistence/CommerceOrderApprovalPersistence.cs`, migration `AddOrderApprovals`, `Api/CommerceOrderApprovalEndpoints.cs` (`GET /approvals`, `POST /orders/{id}/approval`); buyer app trang "Chờ duyệt"; operator chỉ được hủy, không duyệt hộ đơn `pending_approval` |
| 6. Sổ công nợ + duyệt tín dụng | **Xong** | `Infrastructure/Persistence/CommerceReceivables.cs` (bảng `commerce_receivable_entries` chỉ thêm, có trigger; `CommerceCreditGate` khóa theo công ty), migration `AddReceivablesLedger`, `Api/CommerceCreditEndpoints.cs`; hóa đơn ghi khi đơn chuyển `shipped`, thanh toán ghi từ `PaymentCaptured` và operator; operator: phần Công nợ + hàng đợi Duyệt tín dụng trên trang Công ty B2B |
| 7. MISA AMIS / meInvoice | **Một phần**: xuất file | `Infrastructure/Persistence/CommerceAccountingExport.cs`; `GET /commerce/admin/accounting/export/{customers|sales|receipts}?from&to` (CSV UTF-8 BOM, tên cột theo cách gọi của AMIS; kế toán ghép cột khi nhập); nút "Xuất cho MISA" trên trang Công ty B2B. **Chưa làm**: đồng bộ qua API AMIS (cần đặc tả "Kết nối ứng dụng") và lấy số dư công nợ từ AMIS |

Bổ sung sau bước 7 (2026-12-04):
- **Báo giá theo dòng → đơn hàng**: operator nhập đơn giá từng dòng RFQ (tổng = tổng các dòng, đơn giá làm tròn theo tiền tệ); buyer chấp nhận rồi bấm "Đặt hàng theo báo giá" (`POST /commerce/rfqs/{id}/order`). Đơn đi qua phê duyệt công ty và cổng tín dụng như checkout; mỗi báo giá thành tối đa một đơn (id đơn suy ra từ báo giá, khóa dòng RFQ khi gắn). Báo giá chỉ có tổng thì không đặt hàng trực tiếp được.
- **Đặt đơn nguyên tử**: xóa giỏ và thông báo nằm trong transaction tạo đơn.
- **Khóa lạc quan**: sản phẩm và RFQ có version (`xmin`); operator app gửi `If-Match`, sửa trên dữ liệu cũ trả `409 concurrency_conflict`.
- **Support elevation**: Commerce hỏi IdentityService (`POST /api/v1/internal/support-elevations/verify`, scope `identity.support-elevations.verify`) thay vì từ chối mọi elevation; chưa cấu hình client thì vẫn từ chối.
- **Danh sách đơn operator**: lọc trạng thái, mã đơn/PO/người mua, khoảng ngày; phân trang 50.

Ghi chú triển khai bước 4:
- Giỏ hàng tách theo công ty bằng khóa chủ giỏ `userId#org:<id>` trong cột `UserId` hiện có (không đổi khóa bảng).
- Mua cá nhân khi cờ bật dùng hạng giá của hồ sơ cá nhân (giữ nguyên giá cho buyer lẻ hiện có); danh sách đơn/RFQ cá nhân chỉ gồm bản ghi không thuộc công ty.
- Viewer xem được đơn của công ty nhưng không đặt/gửi RFQ; công ty chưa `active` thì chỉ xem.
- Thứ tự bật: deploy (cờ tắt) → chạy backfill thử, rà `tierRaised`/`needsReview` → chạy thật → bật cờ (`PUT .../services/commerceservice/env`).

Ghi chú triển khai bước 5:
- Đơn cần duyệt lưu trạng thái `pending_approval`, **không** ghi `OrderPlaced`/yêu cầu thanh toán; lần duyệt cuối ghi cả hai trong cùng transaction (khóa dòng đơn để hai người duyệt cùng lúc không phát hai lần).
- Hết hạn 7 ngày: job nền `CommerceApprovalExpiryWorker` hủy đơn chờ duyệt quá hạn và báo người đặt; khi đặt đơn, người duyệt (admin/approver, trừ người đặt) nhận thông báo trong app. E-mail cho người duyệt vẫn là giai đoạn sau.

Ghi chú triển khai bước 6:
- Cổng tín dụng chạy trong transaction lưu đơn (và ở lần duyệt cuối của buyer), dưới khóa advisory theo công ty: chỉ công ty trả sau (`net15/30/60`); vượt hạn mức hoặc có nợ quá hạn → `credit_review`, không phát `OrderPlaced`.
- Quyền riêng (migration IdentityService `20261204120000_SeedCommerceCustomerAndCreditPermissions`): `commerce.customers.manage` (công ty, thành viên, lời mời, hạng giá, backfill), `commerce.credit.approve` (duyệt tín dụng), `commerce.receivables.record` (ghi công nợ). Migration cấp cả ba cho mọi vai trò đang có `commerce.orders.update`, nên không ai mất quyền; quản trị có thể thu hẹp sau. Xem công nợ và hàng đợi vẫn cần `commerce.orders.view`.
- Yêu cầu thanh toán (`PaymentAuthorizationRequested`) vẫn ghi outbox cho mọi đơn đã chấp nhận, nhưng production chưa có Billing và các consumer saga thanh toán đang tắt (`Consumers:PaymentAuthorizedCaptureEnabled`/`PaymentCapturedShipmentEnabled` không đặt), nên không thu tiền ngay. Khi nối Billing thật: bỏ qua thu tiền cho công ty trả sau (`net15/30/60`).

Ghi chú triển khai bước 3 (thay cho bảng `commerce_buyer_invitations` trong thiết kế ban đầu: token mời là token đặt lại mật khẩu do Identity phát, Commerce thêm thành viên ngay khi Identity trả `userId`):
- Tài khoản mới được tạo **không có vai trò**, mật khẩu ngẫu nhiên không ai biết, chưa xác nhận e-mail; người được mời đặt mật khẩu qua liên kết `/account/activate` (dùng `POST /api/v1/auth/reset-password`), việc này xác nhận luôn e-mail.
- Tài khoản đã có (cùng e-mail) chỉ được thêm membership tenant buyer và thành viên công ty; không gửi e-mail kích hoạt. Tài khoản đã khóa → `409 account_inactive`.
- **Cấu hình cần làm trước khi dùng** (chưa có thì API mời trả `503 invitations_not_configured`):
  1. admin-app → tạo client workload (client credentials) cho CommerceService, cấp scope `identity.buyer-accounts.provision` (tạo scope nếu chưa có).
  2. IdentityService env: `Identity__BuyerProvisioning__AllowedClientIds__0=<client id>`, `Identity__BuyerProvisioning__ActivationUrl=https://<buyer app>/account/activate`, `Identity__BuyerProvisioning__TenantKeys__0=manufacturing`.
  3. CommerceService env: `Commerce__BuyerInvitations__IdentityBaseUrl`, `__ClientId`, `__ClientSecret` (secret từ Vault), `__BuyerTenantKey` (`__TokenEndpoint` không bắt buộc, mặc định `{IdentityBaseUrl}/connect/token`). Các khóa này đã có trong `service-env.production.json`, mặc định tắt — xem doc 13.

### Gửi e-mail kích hoạt (IdentityService)
E-mail kích hoạt đi qua outbox e-mail của IdentityService và provider `ExternalProviders:Email`. Provider hỗ trợ: `noop` (mặc định — **không gửi gì**), `http`, `cloudflare`, và từ 2026-12-04 `smtp`. Production đã bật `cloudflare` trong `appsettings.Production.json` (`no-reply@nacoms.com.vn`), nên thư kích hoạt dùng đường đó; Gmail SMTP dưới đây chỉ là phương án thay thế. Xem [13-cau-hinh-production-buyer.vi.md](13-cau-hinh-production-buyer.vi.md) mục 4.

Dùng Gmail (`smtp`):
1. Bật xác minh 2 bước cho tài khoản Gmail, tạo **mật khẩu ứng dụng** (không dùng mật khẩu đăng nhập).
2. Lưu mật khẩu ứng dụng vào Vault, ví dụ `secret/his-hope/identity/email-smtp`, khóa `password`.
3. IdentityService env: `ExternalProviders__Email__Enabled=true`, `__Provider=smtp`, `__SmtpHost=smtp.gmail.com`, `__SmtpPort=587`, `__SmtpUsername=<địa chỉ Gmail>`, `__From=<địa chỉ Gmail>`, `__ApiKeySecretPath=<đường dẫn Vault>`, `__ApiKeySecretKey=password`.
4. Gmail giới hạn số thư/ngày và có thể đánh dấu thư từ địa chỉ @gmail.com gửi thay tên miền khác là spam; về lâu dài nên dùng tên miền nacoms.com.vn (Cloudflare Email đã có sẵn provider).

Job hết hạn duyệt quét lần lượt từng tenant trong phạm vi tenant đó (`Commerce:Organizations:ApprovalExpiryTenants`, mặc định tenant của buyer), nên vẫn chạy khi bật RLS bắt buộc.

### MFA cho quản trị công ty (quyết định 2026-12-04: chỉ quản trị)
- Thành viên vai trò `admin` phải đăng nhập bằng yếu tố thứ hai (`amr` có mfa/otp/totp/passkey/hwk/device_approval) mới xem danh sách thành viên và mời người; nếu không, API trả `403 mfa_required` và `GET /commerce/organization` trả `mfaRequired: true`. Tắt bằng `Commerce:Organizations:RequireMfaForCompanyAdmins=false`.
- Buyer app: trang `/account/security` bật ứng dụng xác thực qua `POST /api/v1/auth/mfa/enroll` và `/mfa/verify` của IdentityService; xác nhận xong mọi phiên cũ bị thu hồi, người dùng đăng nhập lại bằng mật khẩu + mã. Trang Công ty hiện nhắc khi còn thiếu.
- Người duyệt, người đặt hàng, người xem và khách lẻ không bắt buộc MFA (có thể tự bật).

