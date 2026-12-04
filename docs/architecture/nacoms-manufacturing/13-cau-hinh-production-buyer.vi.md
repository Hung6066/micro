# Cấu hình production cho buyer B2B (công ty buyer, lời mời, e-mail, VAT, MISA)

Trạng thái: **runbook, chưa áp dụng** (2026-12-04). Áp dụng sau khi các commit buyer B2B đã deploy (CI deploy theo thứ tự: ManufacturingService → IdentityService → CommerceService → hai app).

## 0. Cơ chế cấu hình

- Env production của từng service nằm ở `docker/openship/service-env.production.json` (khóa `services.<tên service>`); workflow `.github/workflows/openship-deploy.yml` chạy `scripts/openship/sync-service-env.mjs` để đẩy lên Openship project `micro`. Giá trị `${NAME}` (bắt buộc) hoặc `${NAME:-mặc định}` lấy từ GitHub secrets.
- Thêm biến mới vào compose **không** đủ: pod chỉ nhận env đã đẩy lên Openship (`PUT …/services/<svc>/env` qua script trên).
- Bí mật dài hạn (mật khẩu SMTP, client secret, `app_id`/`access_code` MISA) đặt trong **Vault** hoặc GitHub secret; không ghi vào repo, không in ra log.
- Mọi khóa dưới đây dùng dạng `${NAME:-mặc định}` với mặc định "tắt", để đẩy file trước khi có secret không làm hỏng deploy và không đổi hành vi.

## 1. Đề xuất bổ sung vào `service-env.production.json`

```jsonc
"identityservice": {
  // … giữ nguyên các khóa hiện có …
  // Lời mời buyer (bước 3). Rỗng = endpoint cấp tài khoản tắt.
  "Identity__BuyerProvisioning__AllowedClientIds__0": "${MICRO_COMMERCE_PROVISIONING_CLIENT_ID:-}",
  "Identity__BuyerProvisioning__TenantKeys__0": "manufacturing",
  "Identity__BuyerProvisioning__ActivationUrl": "${MICRO_BUYER_APP_ORIGIN:-}/account/activate",
  // Gửi e-mail. noop = không gửi; đổi sang smtp khi đã có mật khẩu ứng dụng trong Vault.
  "ExternalProviders__Email__Enabled": "${MICRO_EMAIL_ENABLED:-false}",
  "ExternalProviders__Email__Provider": "${MICRO_EMAIL_PROVIDER:-noop}",
  "ExternalProviders__Email__SmtpHost": "smtp.gmail.com",
  "ExternalProviders__Email__SmtpPort": "587",
  "ExternalProviders__Email__SmtpUsername": "${MICRO_EMAIL_SMTP_USERNAME:-}",
  "ExternalProviders__Email__From": "${MICRO_EMAIL_FROM:-}",
  "ExternalProviders__Email__ApiKeySecretPath": "${MICRO_EMAIL_SECRET_PATH:-}",
  "ExternalProviders__Email__ApiKeySecretKey": "password"
},
"commerceservice": {
  // … giữ nguyên các khóa hiện có …
  "Commerce__Organizations__Enabled": "${MICRO_COMMERCE_ORGANIZATIONS_ENABLED:-false}",
  "Commerce__Organizations__RequireMfaForCompanyAdmins": "true",
  "Commerce__Organizations__ApprovalExpiryTenants__0": "manufacturing",
  "Commerce__Pricing__Currency": "VND",
  "Commerce__Pricing__VatRate": "${MICRO_COMMERCE_VAT_RATE:-0.08}",
  "Commerce__Pricing__PricesIncludeVat": "true",
  "Commerce__BuyerInvitations__IdentityBaseUrl": "${MICRO_JWT_AUTHORITY}",
  "Commerce__BuyerInvitations__TokenEndpoint": "${MICRO_JWT_AUTHORITY}/connect/token",
  "Commerce__BuyerInvitations__ClientId": "${MICRO_COMMERCE_PROVISIONING_CLIENT_ID:-}",
  "Commerce__BuyerInvitations__ClientSecret": "${MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET:-}",
  "Commerce__BuyerInvitations__BuyerTenantKey": "manufacturing"
}
```

Kiểm tra trước khi đẩy: `node scripts/openship/sync-service-env.mjs --project micro --env production --dry-run`.

## 2. GitHub variables / secrets cần tạo (repo `micro`)

| Secret | Giá trị | Khi nào |
|---|---|---|
| `MICRO_BUYER_APP_ORIGIN` | origin công khai của buyer app, ví dụ `https://nacoms.com.vn` | trước khi mời |
| `MICRO_COMMERCE_PROVISIONING_CLIENT_ID` | id client workload tạo ở bước 3 | trước khi mời |
| `MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET` | secret của client đó | trước khi mời |
| `MICRO_EMAIL_ENABLED` / `MICRO_EMAIL_PROVIDER` | `true` / `smtp` (hoặc `cloudflare`) | khi bật e-mail |
| `MICRO_EMAIL_SMTP_USERNAME`, `MICRO_EMAIL_FROM` | địa chỉ Gmail gửi thư | khi bật e-mail |
| `MICRO_EMAIL_SECRET_PATH` | đường dẫn Vault chứa mật khẩu ứng dụng, ví dụ `secret/his-hope/identity/email-smtp` | khi bật e-mail |
| `MICRO_COMMERCE_VAT_RATE` | thuế suất kế toán xác nhận (0.08 / 0.1) | trước khi bật công ty |
| `MICRO_COMMERCE_ORGANIZATIONS_ENABLED` | `true` | **bước cuối** (mục 6) |

### 2a. Đưa biến vào workflow
`scripts/openship/sync-service-env.mjs` chỉ đọc biến môi trường của bước chạy, nên phải thêm vào khối `env:` của bước "sync service env" trong `.github/workflows/openship-deploy.yml` (giá trị không bí mật dùng `vars`, bí mật dùng `secrets`):

```yaml
          MICRO_BUYER_APP_ORIGIN: ${{ vars.MICRO_BUYER_APP_ORIGIN }}
          MICRO_COMMERCE_ORGANIZATIONS_ENABLED: ${{ vars.MICRO_COMMERCE_ORGANIZATIONS_ENABLED }}
          MICRO_COMMERCE_VAT_RATE: ${{ vars.MICRO_COMMERCE_VAT_RATE }}
          MICRO_EMAIL_ENABLED: ${{ vars.MICRO_EMAIL_ENABLED }}
          MICRO_EMAIL_PROVIDER: ${{ vars.MICRO_EMAIL_PROVIDER }}
          MICRO_EMAIL_SMTP_USERNAME: ${{ vars.MICRO_EMAIL_SMTP_USERNAME }}
          MICRO_EMAIL_FROM: ${{ vars.MICRO_EMAIL_FROM }}
          MICRO_EMAIL_SECRET_PATH: ${{ vars.MICRO_EMAIL_SECRET_PATH }}
          MICRO_COMMERCE_PROVISIONING_CLIENT_ID: ${{ secrets.MICRO_COMMERCE_PROVISIONING_CLIENT_ID }}
          MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET: ${{ secrets.MICRO_COMMERCE_PROVISIONING_CLIENT_SECRET }}
```

Biến chưa đặt sẽ rơi về mặc định trong `${NAME:-…}` (tính năng tắt), nên thêm khối này trước cũng an toàn.

## 3. Client workload cho CommerceService (admin-app)

1. admin-app → Clients → tạo client loại **workload / client credentials**, tên gợi ý `commerce-buyer-provisioning`.
2. Tạo scope `identity.buyer-accounts.provision` nếu chưa có, cấp cho client này (chỉ client này).
3. Lấy client id + secret → hai GitHub secret ở mục 2. Không cấp quyền người dùng hay vai trò nào khác.
4. Kiểm tra: token của client có `principal_type=workload` và scope trên; gọi thử `POST /api/v1/provisioning/buyer-accounts` bằng token người dùng phải trả 403.

## 4. E-mail kích hoạt (IdentityService)

- Gmail: bật xác minh 2 bước, tạo **mật khẩu ứng dụng**; ghi vào Vault ở đường dẫn `MICRO_EMAIL_SECRET_PATH`, khóa `password` (IdentityService đọc qua Vault, không qua env).
- Thứ tự: ghi Vault → đặt secrets → đẩy env → khởi động lại IdentityService (sync env tự làm) → gửi thư thử bằng "Quên mật khẩu" tới hộp thư nội bộ.
- Giới hạn Gmail (khoảng vài trăm thư/ngày) và rủi ro rơi vào spam; khi có thể, chuyển sang `cloudflare` với tên miền nacoms.com.vn (`ExternalProviders__Email__AccountId`, token Cloudflare trong Vault).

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
