# Kế hoạch áp dụng PAR (RFC 9126) cho các client đang chạy trong k3s

Trạng thái: **đề xuất**, chưa thực hiện. Ngày lập: 2026-12-03.

Phạm vi: chỉ các client OIDC dùng luồng authorization code mà app của nó đang chạy trong cụm k3s production. Danh sách được đối chiếu với workload và cấu hình đang chạy ngày 2026-12-03.

## 1. Hiện trạng

- IdentityService đã mở `/connect/par`. Discovery production công bố `require_pushed_authorization_requests: false`.
- Cấu hình nằm ở mục `Oidc:Par` ([PushedAuthorizationHandlers.cs](../../src/Services/IdentityService/IdentityService.Api/Handlers/PushedAuthorizationHandlers.cs)).
  - `RequiredClients` hiện rỗng: deployment `micro-identityservice` không đặt biến `Oidc__Par__*`.
  - Client nào có quyền `ept:authorization` thì được gửi PAR. Không cần sửa quyền của client.
- Chưa client nào gửi qua PAR.
- Để bắt buộc PAR cho một client, thêm `client_id` đó vào `Oidc__Par__RequiredClients__<n>`. Danh sách được đọc lại ở mỗi request, nên đổi không cần restart. Bỏ client ra khỏi danh sách là rollback.

**Nguyên tắc:** client chuyển sang gửi PAR trước. Chỉ khi đã chạy ổn định thì mới thêm client vào `RequiredClients`. Sản phẩm bên thứ ba không có tùy chọn PAR thì không bao giờ bị bắt buộc, vì làm vậy sẽ khóa đăng nhập.

## 2. Client đang chạy trong k3s

| # | client_id | Workload (namespace) | Loại | Ai dựng yêu cầu đăng nhập | Hỗ trợ PAR |
|---|---|---|---|---|---|
| 1 | `his-hope-admin` | `micro-admin-app` (micro-production) | SPA public + PKCE | Code của mình: `angular-auth-oidc-client` 19.0.2 | Có (`usePushedAuthorisationRequests`), chưa bật |
| 2 | `os-da4bd6fce0a54c01b2b3cbe4e49bcec9` | `micro-internal-operator-app` | SPA public + PKCE | Như trên | Có, chưa bật |
| 3 | `os-8499d21dd5acb92f2d123b6b9cfb5176` | `micro-manufacturing-buyer-app` | SPA public + PKCE | Như trên | Có, chưa bật |
| 4 | `openship-platform` | `openship-api` + `openship-dashboard` (openship-apps) | Web confidential + PKCE | Code tự viết (`organization-oidc.protocol.ts`, plugin better-auth) | Phải tự thêm |
| 5 | `openship-grafana` | `openship-grafana` (openship-monitoring) | Public + PKCE | Grafana generic_oauth | Chưa xác nhận |
| 6 | `openship-headscale` | `headscale` (openship-access) | Confidential + PKCE | Headscale | Chưa xác nhận |
| 7 | `openship-vault` | `vault-k3s-*` (openship-vault) | Confidential | Vault oidc auth method | Chưa xác nhận |

Về client_id của hai app operator và buyer:

- Production dùng client do OpenShip cấp (`os-…`), ghi trong `/runtime-config.openship.js`.
- File này ghi đè giá trị `manufacturing-app`, `tech-console` và `customer-factory-x-app` có sẵn trong image.

**Ngoài phạm vi** (không chạy trong k3s hoặc không phải luồng đăng nhập người dùng):

- Không có workload trong k3s: `his-hope-spa`, `his-hope-dashboard`, các customer portal, hai app mobile.
- Warpgate chạy trên host .19, kubelogin chạy trên máy từng người.
- Headplane không có cấu hình OIDC.
- pgAdmin và RedisInsight nằm sau console gateway.
- Các client `client_credentials`: `openship-console-gateway`, `openship-db-access-gateway`, `openship-api-agent-root-revoke` và các client M2M khác.

## 3. Các đợt triển khai

### Đợt 1: ba SPA micro (#1, #2, #3): không áp dụng

Cập nhật 2026-12-03: cả ba app đều chạy `bffOnly: true` (`core/services/auth.service.ts`).

- Khi đăng nhập, app chuyển thẳng tới `/Account/Login` trên cùng domain để nhận cookie BFF. Không có request `/connect/authorize` nào, nên cũng không có gì để gửi qua PAR. Đã kiểm tra trên operator.nacoms.com.vn.
- `oidcSecurityService.authorize()` chỉ còn được gọi ở nhánh dự phòng thử thách MFA.
- IdentityService production không mở CORS cho các domain này, nên bật `usePushedAuthorisationRequests` cũng không có tác dụng. Vì vậy không bật.

Phần dưới đây giữ lại để tham khảo.

#### (Tham khảo) Cách làm nếu một SPA chuyển sang luồng OIDC thật

1. Thêm cờ `oidcUsePar` vào `window.__HISHOPE_CONFIG__`, mặc định `false`, và truyền cờ này vào `usePushedAuthorisationRequests` trong `app.config.ts` của ba app. Bật hay tắt chỉ cần sửa runtime-config, không cần build lại.
2. Pilot với `his-hope-admin`: bật cờ trong `runtime-config.openship.js`, cấu hình này do OpenShip render.
3. Kiểm tra:
   - Đăng nhập kèm MFA và kèm passkey.
   - Silent renew vẫn chạy.
   - Đăng nhập lại sau khi hết phiên.
   - Log có `POST /connect/par` trả 201. Request `/connect/authorize` chỉ còn `client_id` và `request_uri`.
4. Bật cho #2 và #3.

### Đợt 2: OpenShip SSO (#4): đã viết code (openship `17a33fd13`), chưa deploy

1. Trong `organization-oidc.protocol.ts`:
   - Nếu discovery có `pushed_authorization_request_endpoint`, POST tham số đăng nhập kèm xác thực client lên đó.
   - Sau đó chuyển hướng tới `authorize?client_id=…&request_uri=…`.
   - Thêm cờ env `OPENSHIP_SSO_PAR`.
2. Đây là client confidential, nên đợt này cho lợi ích lớn nhất: chỉ backend OpenShip khởi tạo được yêu cầu đăng nhập.
3. Rollout openship-api theo quy tắc điều phối: báo các phiên khác, kiểm tra deploy đang chạy, không deploy trong khung 17:00–21:59Z.

### Đợt 3: bắt buộc

Sau khi #1–#4 chạy PAR ổn định 7 ngày, thêm vào cấu hình `micro-identityservice`:

```
Oidc__Par__RequiredClients__0=his-hope-admin
Oidc__Par__RequiredClients__1=os-da4bd6fce0a54c01b2b3cbe4e49bcec9
Oidc__Par__RequiredClients__2=os-8499d21dd5acb92f2d123b6b9cfb5176
Oidc__Par__RequiredClients__3=openship-platform
```

Lưu ý: client `os-…` đổi id khi OpenShip xoay vòng client (thêm hậu tố `-g<hash>`). Trước khi xoay, phải cập nhật danh sách này, hoặc thay bằng cách gắn `ft:par` cho client lúc cấp.

Sau khi bắt buộc, kiểm tra:

- Request `/connect/authorize` kiểu cũ (không có `request_uri`) bị từ chối với `invalid_request`.
- Đăng nhập qua PAR vẫn chạy.

### Đợt 4: Grafana, Headscale, Vault (#5–#7)

- Kiểm tra tài liệu chính thức của đúng phiên bản đang chạy. Nếu có tùy chọn PAR thì bật, chạy ổn định, rồi mới bắt buộc.
- Nếu không có, giữ các client này ngoài `RequiredClients`. Ba console này đã nằm sau tailnet và gateway nhận diện người dùng.

## 4. Theo dõi

- Đếm request `/connect/authorize` không có `request_uri`, tách theo `client_id`. Con số này phải về 0 trước khi bắt buộc client đó.
- Theo dõi lỗi `invalid_request_uri`. Nếu người dùng đăng nhập kèm MFA lâu hơn 600 giây, tăng `Oidc__Par__RequestUriLifetimeSeconds`.
