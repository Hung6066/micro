# Cấu hình production cho buyer B2B (công ty buyer, lời mời, e-mail, VAT, MISA)

Trạng thái: **khóa đã có trong repo, mặc định tắt** (2026-12-04). Các khóa ở mục 1 đã nằm trong `service-env.production.json` và workflow; chưa đặt biến nào thì hành vi không đổi. Bật theo thứ tự mục 2 → 6 sau khi các commit buyer B2B đã deploy (CI deploy theo thứ tự: ManufacturingService → IdentityService → CommerceService → hai app).

## 0. Cơ chế cấu hình

- Env production của từng service nằm ở `docker/openship/service-env.production.json` (khóa `services.<tên service>`); workflow `.github/workflows/openship-deploy.yml` chạy `scripts/openship/sync-service-env.mjs` để đẩy lên Openship project `micro`. Giá trị `${NAME}` (bắt buộc) hoặc `${NAME:-mặc định}` lấy từ GitHub secrets.
- Thêm biến mới vào compose **không** đủ: pod chỉ nhận env đã đẩy lên Openship (`PUT …/services/<svc>/env` qua script trên).
- Bí mật dài hạn (mật khẩu SMTP, client secret, `app_id`/`access_code` MISA) đặt trong **Vault** hoặc GitHub secret; không ghi vào repo, không in ra log.
- Mọi khóa dưới đây dùng dạng `${NAME:-mặc định}` với mặc định "tắt", để đẩy file trước khi có secret không làm hỏng deploy và không đổi hành vi.

## 1. Khóa đã thêm vào `service-env.production.json`

```jsonc
"identityservice": {
  // Lời mời buyer (bước 3). Client id rỗng = endpoint cấp tài khoản từ chối mọi lời gọi.
  "Identity__BuyerProvisioning__AllowedClientIds__0": "${MICRO_COMMERCE_PROVISIONING_CLIENT_ID:-}",
  "Identity__BuyerProvisioning__TenantKeys__0": "manufacturing",
  // URL đầy đủ của trang kích hoạt. Rỗng = tạo tài khoản nhưng không gửi thư kích hoạt.
  "Identity__BuyerProvisioning__ActivationUrl": "${MICRO_BUYER_ACTIVATION_URL:-}",
  // Commerce hỏi Identity xác minh support elevation (ghi xuyên tenant). Rỗng = mọi elevation bị từ chối.
  "Identity__SupportElevationVerification__AllowedClientIds__0": "${MICRO_COMMERCE_PROVISIONING_CLIENT_ID:-}"
},
"commerceservice": {
  "Commerce__Organizations__Enabled": "${MICRO_COMMERCE_ORGANIZATIONS_ENABLED:-false}",
  "Commerce__Organizations__RequireMfaForCompanyAdmins": "true",
  "Commerce__Organizations__ApprovalExpiryTenants__0": "manufacturing",
  "Commerce__Pricing__Currency": "VND",
  "Commerce__Pricing__VatRate": "${MICRO_COMMERCE_VAT_RATE:-0.08}",
  "Commerce__Pricing__PricesIncludeVat": "true",
  // Rỗng = lời mời trả 503 invitations_not_configured. Token endpoint = {URL}/connect/token.
  "Commerce__BuyerInvitations__IdentityBaseUrl": "${MICRO_COMMERCE_IDENTITY_URL:-}",
  "Commerce__BuyerInvitations__ClientId": "${MICRO_COMMERCE_PROVISIONING_CLIENT_ID:-}",
  "Commerce__BuyerInvitations__ClientSecret": "${MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET:-}",
  "Commerce__BuyerInvitations__BuyerTenantKey": "manufacturing"
}
```

- Tiền tệ, VAT 8 % và "giá đã gồm VAT" trùng mặc định trong code, nên đẩy env không đổi cách tính giá.
- **Không** thêm khóa `ExternalProviders__Email__*`: `appsettings.Production.json` của IdentityService đã bật e-mail qua Cloudflare (`no-reply@nacoms.com.vn`, khóa API ở Vault `email/cloudflare`). Đặt `Enabled=false`/`noop` qua env sẽ tắt thư quên mật khẩu đang chạy. Xem mục 4.

Kiểm tra trước khi đẩy: `node scripts/openship/sync-service-env.mjs --project micro --env production --dry-run`.

## 2. GitHub variables / secrets cần tạo (repo `micro`)

| Tên | Loại | Giá trị | Khi nào |
|---|---|---|---|
| `MICRO_COMMERCE_IDENTITY_URL` | variable | URL IdentityService mà pod Commerce gọi tới, ví dụ `https://identity-api.nacoms.com.vn` (không có `/` cuối) | trước khi mời |
| `MICRO_BUYER_ACTIVATION_URL` | variable | URL đầy đủ, ví dụ `https://<origin buyer app>/account/activate` | trước khi mời |
| `MICRO_COMMERCE_PROVISIONING_CLIENT_ID` | secret | id client workload tạo ở bước 3 | trước khi mời |
| `MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET` | secret | secret của client đó | trước khi mời |
| `MICRO_COMMERCE_VAT_RATE` | variable | thuế suất kế toán xác nhận (0.08 / 0.1) | trước khi bật công ty |
| `MICRO_COMMERCE_ORGANIZATIONS_ENABLED` | variable | `true` | **bước cuối** (mục 6) |

### 2a. Workflow
Đã thêm vào khối `env:` của bước "Sync per-service environment" trong `.github/workflows/openship-deploy.yml`. Biến chưa đặt rơi về mặc định trong `${NAME:-…}` (tính năng tắt). Sau khi tạo biến, chạy lại workflow (hoặc push tiếp theo) để đẩy env; script sync khởi động lại service.

## 3. Client workload cho CommerceService (admin-app)

1. admin-app → Clients → tạo client loại **workload / client credentials**, tên gợi ý `commerce-buyer-provisioning`.
2. Tạo hai scope nếu chưa có và cấp cho client này (chỉ client này): `identity.buyer-accounts.provision` (mời buyer) và `identity.support-elevations.verify` (Commerce xác minh support elevation khi operator ghi xuyên tenant; thiếu scope này thì mọi ghi xuyên tenant vào Commerce vẫn bị từ chối như hiện nay).
3. Lấy client id + secret → hai GitHub secret ở mục 2. Không cấp quyền người dùng hay vai trò nào khác.
4. Kiểm tra: token của client có `principal_type=workload` và scope trên; gọi thử `POST /api/v1/provisioning/buyer-accounts` bằng token người dùng phải trả 403.

## 4. E-mail kích hoạt (IdentityService)

- Production đang gửi thư qua **Cloudflare Email** (cấu hình trong `appsettings.Production.json`). Thư kích hoạt buyer dùng cùng đường này; không cần Gmail.
- Kiểm tra trước khi mời: "Quên mật khẩu" tới một hộp thư nội bộ phải nhận được thư; xem thư có vào spam không.
- Chỉ khi cần chuyển sang Gmail SMTP: tạo mật khẩu ứng dụng Gmail, ghi vào Vault (khóa `password`), rồi thêm vào `services.identityservice` các khóa `ExternalProviders__Email__Provider=smtp`, `SmtpHost=smtp.gmail.com`, `SmtpPort=587`, `SmtpUsername`, `From`, `ApiKeySecretPath`, `ApiKeySecretKey=password` — giá trị cố định, không dùng mặc định `noop`.

## 5. Quyền và vai trò

- Migration IdentityService `20261204120000_SeedCommerceCustomerAndCreditPermissions` tự cấp `commerce.customers.manage`, `commerce.credit.approve`, `commerce.receivables.record` cho mọi vai trò đang có `commerce.orders.update`. Sau deploy, rà trong admin-app và thu hẹp nếu cần (ví dụ chỉ kế toán có `commerce.receivables.record`).
- Operator đang đăng nhập phải đăng nhập lại để token có quyền mới.

## 6. Bật công ty buyer (theo thứ tự)

1. Deploy xong, cờ `Commerce__Organizations__Enabled=false`.
2. operator-app → Công ty B2B: gọi backfill **chạy thử**: `POST /api/v1/commerce/admin/organizations/backfill?dryRun=true`; rà `tierRaised` (công ty bị nâng hạng giá) và `needsReview` (gộp theo tên).
3. Sửa dữ liệu nguồn nếu cần (MST, tên công ty trong hồ sơ), chạy lại thử tới khi ổn, rồi chạy thật `dryRun=false`. Lưu báo cáo JSON.
4. Rà các công ty `pending`, thêm địa chỉ xuất hóa đơn, kích hoạt; đặt điều khoản thanh toán / hạn mức cho công ty trả sau (mặc định trả trước).
5. Nếu có công nợ đầu kỳ trong MISA: nhập bút toán `adjustment` (nguồn MISA) cho từng công ty trả sau.
6. Đặt `MICRO_COMMERCE_ORGANIZATIONS_ENABLED=true`, đẩy env. Kiểm tra: buyer thuộc 2 công ty thấy bộ chọn công ty; giá đúng hạng công ty; đơn của khách lẻ không đổi.
7. Quay lại: đặt cờ `false` và đẩy env — luồng cá nhân cũ chạy lại ngay (dữ liệu công ty giữ nguyên).

## 7. Kiểm tra sau khi bật

| Kiểm tra | Cách |
|---|---|
| Thông báo duyệt và job hết hạn | log CommerceService "Cancelled … order(s) that waited for approval"; thông báo trong app người duyệt |
| Cổng tín dụng | đặt hạn mức nhỏ cho công ty thử, đặt đơn vượt → trạng thái "chờ duyệt tín dụng", hàng đợi hiện trên Công ty B2B |
| MFA quản trị công ty | quản trị chưa bật MFA mở trang Công ty → thấy nhắc; sau khi bật và đăng nhập lại → mời được |
| Lời mời | mời một địa chỉ thử → nhận thư → `/account/activate` đặt mật khẩu → đăng nhập |
| Xuất MISA | Công ty B2B → Xuất cho MISA → mở bằng Excel, đúng dấu tiếng Việt |
| Audit | Nhật ký → nguồn Thương mại → kiểm tra toàn vẹn chuỗi |

## 8. MISA AMIS qua API

Chưa bật; xem [12-tich-hop-misa-amis.vi.md](12-tich-hop-misa-amis.vi.md) mục 7 cho việc cần chuẩn bị (app_id, access_code, tài khoản kế toán, URL callback). Khi triển khai sẽ thêm `Commerce__Accounting__Provider` và các secret `MICRO_MISA_APP_ID`, `MICRO_MISA_ACCESS_CODE` (qua Vault).
