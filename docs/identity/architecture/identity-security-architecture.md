---
title: Kiến trúc bảo mật IdentityService (tháng 11/2026)
type: architecture
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Kiến trúc bảo mật IdentityService và admin-app (các thay đổi tháng 11/2026)

Tài liệu này mô tả những gì đã chạy production từ 2026-11-01 đến 2026-12-01 mà chưa có tài liệu: đăng nhập phân tầng,
step-up, chính sách rủi ro, truy cập console OpenShip, break-glass bốn mắt, thu hồi phiên khi nghỉ việc, client workload,
Database Access phần A, scorecard Zero Trust, thiết bị đã biết và hộp thư e-mail. Mọi khoá cấu hình, route và giá trị mặc
định dưới đây được đọc từ mã nguồn nhánh `developer` (commit tới `8546c591`) và từ
`src/Services/IdentityService/IdentityService.Api/appsettings.Production.json`. Nền tảng chung (OpenIddict, BFF, AAL) xem
[ADR 013](../../adr/013-openiddict-identity-service.md), [ADR 015](../../adr/015-nist-aal-assurance-policy.md) và
[cổng tài liệu Identity](../README.md).

Thiết kế phía OpenShip (gateway, Warpgate, Vault, db-access-gateway) nằm ở repo `openship`:
`docs/security/db-access-design.md`, `docs/security/zt-3.5-risk-scoring.md`, `docs/security/zt-3.4-automated-response.md`,
`docs/runbooks/infra-access.md`, `docs/runbooks/secure-service-access.md`.

## 1. Tổng quan

```mermaid
flowchart LR
    U[Người dùng / operator] -->|OIDC code + PKCE| IS[IdentityService]
    AA[admin-app] -->|BFF cookie| IS
    IS -->|ID token: amr, auth_time, groups| WG[Warpgate / Vault / Headplane / Grafana]
    GW[OpenShip console gateway] -->|client_credentials, openship.console.access| IS
    API[OpenShip API] -->|openship.agent.root.revoke, openship.db-access.revoke| IS
    DBG[db-access-gateway] -->|openship.db-access.gateway| IS
    IS -->|session token aud=db-access| DBG
    IS --> PG[(Postgres identity)]
    IS --> R[(Redis: phiên rủi ro, outbox, prompt)]
    IS -->|query relay mTLS| LOKI[(Loki openship-access-audit)]
    PROM[Prometheus job openship-micro-identityservice] -->|/metrics| IS
```

| Tầng | Khi nào | Điều kiện | Nơi thực thi |
|---|---|---|---|
| Tầng 1 | Mọi đăng nhập | Mật khẩu + MFA (`Security:RequireMfa=true`) | `/Account/Login`, `/Account/Mfa` |
| Tầng 2 | Client đặc quyền (Warpgate, Vault, Headplane) | Đăng nhập không quá 60 phút và có MFA | `/connect/authorize` (`Security:ClientMaxAuthAge`) |
| Tầng 3 | Break-glass, agent root, support elevation, ghi IAM | MFA trong 15 phút; passkey với tài khoản đặc quyền | `StepUpAuthenticationGuard` + `AssurancePolicyMiddleware` |
| Rủi ro | Hành trình `admin-write`, `break-glass` | Phiên rủi ro medium phải step-up, high bị từ chối | `RiskPolicyGate` (`Security:RiskPolicy:Mode=Enforce`) |

## 2. Đăng nhập phân tầng và step-up

### 2.1 Tầng 2: tuổi đăng nhập tối đa theo client

- Khoá: `Security:ClientMaxAuthAge`, danh sách `{ ClientId, MaxAuthAgeMinutes, RequireMfa }`
  (`IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy`). Production: `openship-warpgate`, `openship-vault`,
  `openship-headplane`, mỗi client 60 phút, `RequireMfa=true` (Headplane thêm ngày 2026-11-30, commit `42fdc974`).
- Giá trị phút sai hoặc thiếu rơi về 60 (khoảng hợp lệ 1–1440); thiếu `RequireMfa` nghĩa là `true`. Một mục viết dở
  không bao giờ yếu hơn chính sách dự định.
- Thực thi tại `/connect/authorize` kể cả khi client không gửi `max_age`. Nếu claim `auth_time` của cookie cũ hơn giới
  hạn hoặc `amr` không có yếu tố thứ hai: cookie bị sign-out, người dùng được chuyển tới
  `/Account/Login?returnUrl=<toàn bộ authorize request>` (PKCE, `state`, `nonce` giữ nguyên) nên không lặp.
- Client yêu cầu MFA mà người dùng chưa đăng ký MFA: trả `access_denied` (Forbid) và ghi log cảnh báo, không lặp vòng.
- `max_age` và `prompt=login` do client gửi vẫn áp dụng, bị kẹp tối đa 300 giây.

### 2.2 Tầng 3: MFA mới trong 15 phút

`StepUpAuthenticationGuard.RequireFreshMfa` (mặc định `DefaultMaxAgeMinutes = 15`):

- Yếu tố hợp lệ: `amr` chứa otp/totp/mfa, passkey/webauthn, `hwk` hoặc `device_approval`. Mã khôi phục hoặc chỉ mật khẩu
  không đạt.
- Tài khoản đặc quyền (`super_admin=true` hoặc claim `privileged_account=true`, cấp khi đăng nhập cho thành viên nhóm
  `openship-ops-*`) với `Security:PrivilegedPasskey:Mode=Enforce` phải step-up bằng passkey; nếu không: 403
  `passkey_step_up_required`.
- Thiếu MFA mới: 403 `step_up_required`.
- Áp dụng tại: yêu cầu và phê duyệt break-glass (gồm ghi console JIT), agent root grant (yêu cầu, phê duyệt, thu hồi,
  thiết bị), support elevation (`/api/v1/admin/support-elevations*`, chỉ super admin người), thay đổi người dùng/vai trò,
  phê duyệt thay đổi phân quyền, catalog và phê duyệt Database Access, sự cố admin, thiết bị operator, biên bản rà soát
  quý, nhóm client và IAM control plane (bộ lọc `RequireFreshMfaForMutationFilter` cho mọi POST/PUT/PATCH/DELETE trừ
  lint/compile/analyzer).

### 2.3 Hành trình assurance

`AssurancePolicyMiddleware` ánh xạ đường dẫn sang hành trình trong `config/assurance-policy.v1.json`:
đường dẫn chứa `break-glass` → `break-glass` (khớp trước, vì route break-glass nằm dưới `/api/v1/admin/iam`);
`/api/v1/admin/iam*` và các lệnh ghi dưới `/api/v1/admin` → `admin-write` (aal2, step-up).

Ngoại lệ (quyết định người dùng 2026-12-01, commit `2b79be1a`): các lệnh phiên SQL console
`/api/v1/admin/db-access/grants/{guid}/sessions` và `/{id}[/query|explain|cancel|commit|rollback|export|rows|normalize|index-advisor|ai]`
không thuộc `admin-write`, để console không hỏng 15 phút sau khi đăng nhập. Mỗi lệnh vẫn cần grant đang hiệu lực của chính
người gọi (đã duyệt với MFA mới) và phiên đăng nhập có MFA. Yêu cầu, phê duyệt, thu hồi grant, catalog, masking và
saved query vẫn là `admin-write`.

### 2.4 Passkey cho tài khoản đặc quyền (ZT 2.2)

- `Security:PrivilegedPasskey:Mode` = `Off | Warn | Enforce` (mặc định `Warn`). Production: `Enforce` (commit `bf349e7b`).
- Tiền tố nhóm: `Security:PrivilegedPasskey:GroupPrefix` (mặc định `openship-ops-`); super admin theo
  `Identity:SuperAdmin:UserIds`.
- Khi `Enforce`: tài khoản đặc quyền đã có passkey không được mời dùng TOTP; mã TOTP gửi lên nhận 403
  `passkey_required` (commit `511afa57`); number matching không được đề xuất cho các tài khoản này.

### 2.5 Chính sách rủi ro ZT 3.5 R1

- Điểm rủi ro đăng nhập (R0, `RiskScoring`): tín hiệu sai mật khẩu, sai MFA, thiết bị lạ, tiền tố IP mới, giờ bất thường,
  tái dùng refresh token, khoá gần đây, posture cũ, tín hiệu an ninh host; passkey giảm điểm. Ngưỡng mặc định
  `MediumThreshold=30`, `HighThreshold=60`.
- Kết quả của mỗi lần đăng nhập lưu ở Redis theo người dùng + `auth_time` (`SessionScoreHours=12`). Lỗi chấm điểm hoặc
  Redis: fail-open, ghi `risk_policy_not_evaluated`.
- `Security:RiskPolicy:Mode` = `Off | Report | Enforce` (mặc định `Report`). Production: `Enforce` (commit `7536a462`).
  Đọc lại mỗi lần dùng. Ngoài Development/Testing, file chính sách không nạp được hoặc mode lạ làm dừng khởi động.
- Hành trình `admin-write` và `break-glass` khai báo `maxRiskBand: low`, `highRiskAction: deny`: phiên medium → 403
  `step_up_required`; phiên high → 403 `risk_policy_denied`. Đăng nhập lại với MFA/passkey sau yêu cầu step-up được
  miễn trong `StepUpValidHours=12`. Trên break-glass, đăng nhập passkey không quá `PasskeyOverrideMaxAgeMinutes=15`
  gỡ cả deny (`BreakGlassPasskeyOverride=true`), để người ứng phó sự cố không bị khoá.
- Sự kiện: `risk_policy_step_up_required`, `risk_policy_denied`, `risk_policy_passkey_override`; ở Report:
  `risk_policy_would_step_up`, `risk_policy_would_deny`; mỗi phiên + hành trình tối đa một lần/`EventIntervalMinutes=60`.
- Xem trên admin-app: `IAM > Risk` (`/iam/risk`), API `/api/v1/admin/iam/risk/events`, `/risk/summary`.

### 2.6 Device posture (ZT 2.3)

`Security:DevicePosture:Mode` (production `Warn`): ở `Enforce`, người dùng đặc quyền không có thiết bị đã đăng ký với báo
cáo posture đạt và còn mới sẽ mất mọi nhóm console (`deniedReason` như `no_enrolled_device`, `no_passing_fresh_device`);
break-glass `zerotrust.device.exempt` đã duyệt miễn trừ. Định dạng báo cáo:
[device posture report format](../../security/device-posture-report-format.md).

## 3. Truy cập console OpenShip qua nhóm IAM

- IdentityService là nguồn sự thật. Cấu hình `OpenShip:Console`: `Clients` (production: `openship-headscale`,
  `openship-grafana`, `openship-vault`, `openship-headplane`, `openship-platform`, `openship-warpgate`, `openship-kubectl`),
  `GroupPrefix=openship-console-`, `ExtraGroupPrefixes` mặc định `openship-ops-`, `WritePermission=openship.console.write`.
- Nhóm IAM đang hoạt động có tiền tố trên được phát thành claim nhóm (mảng JSON, cả access và ID token) chỉ cho các client
  console đã cấu hình (commit `e5155363`, `0138ecc7`).
- Quyền ghi console chỉ đến từ break-glass `openship.console.write` đã duyệt, còn hạn (`writeUntil`).
- Nâng quyền hạ tầng: break-glass `openship.node.root` → nhóm `openship-breakglass-node-admin`, `openship.cluster.admin`
  → `openship-breakglass-cluster-admin` (migration `20261124090000`). Token mang các nhóm này không sống quá thời điểm
  grant sớm nhất hết hạn (`ElevatedUntil`).
- API tra cứu cho console gateway: `GET /api/v1/openship/console-access?email=<email>`.
  - Policy `OpenShipConsoleAccess`: principal workload (claim principal type = workload), có `client_id`/`azp` và scope
    `openship.console.access`. Token người không bao giờ đạt. Production bắt buộc HTTPS (400 `https_required`).
  - Trả `{ email, active, groups[], writeUntil, deniedReason? }`, header `Cache-Control: no-store`. Người dùng không tồn
    tại, trùng e-mail hoặc bị vô hiệu hoá đều trả 404 giống nhau.
  - Client: `openship-console-gateway` (confidential, `client_credentials`, scope `openship.console.access`), đăng ký và
    giữ secret phía OpenShip (`scripts/provision-console-gateway-identity.sh` trong repo openship); không seed bằng migration
    micro.
- Mọi đánh giá chạy server-side ở mỗi lần gọi/phát token: gỡ thành viên nhóm hoặc thu hồi break-glass có hiệu lực ở lần tra
  cứu hoặc phát token kế tiếp.

## 4. Break-glass bốn mắt

`AccessGovernanceEndpoints` (map dưới `/api/v1/admin` và `/api/v1/admin/iam`):

| Route | Quyền | Ghi chú |
|---|---|---|
| `GET /break-glass/requests` | `AdminBreakGlassRead` | |
| `POST /break-glass/requests` | `AdminBreakGlassWrite` | MFA ≤ 15 phút; `subjectUserId`, `facilityId`, `permissionCode` thuộc catalog, lý do ≥ 10 ký tự; thời lượng 1–30 phút |
| `POST /break-glass/requests/{id}/approve` | `AdminBreakGlassWrite` | MFA ≤ 15 phút; người yêu cầu và người hưởng quyền không được duyệt (403 `break_glass_self_approval`); chỉ khi `pending` và chưa hết hạn |
| `POST /break-glass/requests/{id}/revoke` | `AdminBreakGlassWrite` | 409 `request_closed` nếu đã thu hồi/hết hạn |

- Hạn (`ExpiresAt`) tính từ lúc yêu cầu, không kéo dài khi duyệt.
- Cả hai bước ghi audit `BREAK_GLASS_REQUEST`/phê duyệt và bản ghi thay đổi phân quyền.
- Hành trình `break-glass` chịu chính sách rủi ro (mục 2.5). Trang admin-app: `/iam/break-glass` (tab Activity và phiên
  Warpgate đang mở, commit `f3747794`).

Agent root grant (SSH root có hạn qua chứng chỉ Vault, commit `6ca849fa`, `9405f2d3`, `52cfc34d`):
`/api/v1/admin/iam/infra-access/agent-root-grants` và `/agent-root-devices`; `InfraAccess:AgentRoot` production:
`VaultMount=ssh-client-signer`, `VaultRole=agent-root`, `Principal=root-breakglass`, 30–1440 phút, chờ duyệt tối đa
60 phút; chọn thiết bị theo grant. Trang `/iam/agent-root`.

## 5. Thu hồi phiên khi nghỉ việc

`UserSessionRevocation.RevokeAllAsync` kết thúc mọi phiên của một người: đánh dấu thu hồi mọi access token (blacklist theo
người dùng, các service đều tôn trọng), thu hồi authorization và refresh/reference token OpenIddict, xoá cache
`hishop:identity:security-version:{userId}` trên Redis để thay đổi áp dụng ở request kế tiếp.

| Đường vô hiệu hoá | Thu hồi | Nguồn |
|---|---|---|
| HR webhook `POST /api/v1/webhook/hr`, sự kiện `employee.terminated` | `IsActive=false`, đổi security stamp, `RevokeAllAsync`, audit `HR_DEACTIVATE` | `HrWebhookEndpoints` |
| SCIM `DELETE /scim/v2/Users/{id}` hoặc PATCH/PUT đặt `active=false` | `RevokeAllAsync` khi chuyển từ active sang inactive, audit `SCIM_*` | `ScimEndpoints` |
| Admin vô hiệu hoá người dùng | blacklist + thu hồi OpenIddict + tín hiệu `user-deactivated` | `UserEndpoints` |
| Admin table / bulk | `RevokeAllAsync` | `AdminTableEndpoints` |
| Sự cố admin | `RevokeAllAsync` | `AdminIncidentEndpoints` |
| "Không phải tôi" | `RevokeAllAsync` + chặn thiết bị + buộc đặt lại mật khẩu | `NotMeEndpoints` |
| LDAP sync | chỉ `IsActive=false` + đổi security stamp (không gọi `RevokeAllAsync`) | `LdapSyncService` |

- HR webhook xác thực bằng HMAC-SHA256: header `X-HisHope-Timestamp`, `X-HisHope-Signature` (`sha256=` tuỳ chọn),
  `X-HisHope-Event-Id`; khoá `HrWebhook:Secret`, lệch giờ `HrWebhook:TimestampToleranceSeconds` (mặc định 300); chống
  phát lại theo chữ ký; thân tối đa 256 KB; rate limit `webhook`.
- LDAP: production `Ldap:Enabled=false` (commit `96fa1705`, không có máy chủ LDAP). Sync chỉ vô hiệu hoá tài khoản do nó
  cấp (login provider `Ldap`), bỏ qua khi kết quả rỗng. Nếu bật LDAP lại, phiên đang mở của người bị vô hiệu hoá chỉ kết
  thúc qua security stamp, không qua blacklist (xem [runbook thu hồi](../runbooks/leaver-session-revocation.md)).

## 6. Client workload và scope

Mọi policy workload yêu cầu: principal workload, có `client_id`/`azp`, có đúng scope chuyên dụng. Token người không đạt;
scope này không thay scope kia.

| Client (tên đăng ký) | Scope | Route | Nơi đăng ký |
|---|---|---|---|
| `openship-console-gateway` | `openship.console.access` | `GET /api/v1/openship/console-access` | Phía OpenShip (admin tạo client); đang chạy, secret trong K8s Secret `console-gateway-identity` |
| `openship-api-agent-root-revoke` | `openship.agent.root.revoke` | `GET /api/v1/openship/agent-root-grants/active`, `POST .../revoke` | Phía OpenShip (`scripts/zero-trust/provision-identity-revoke-client.sh`); scope do migration `20261128100000`; đang chạy, secret trong `openship-apps/identity-agent-root-revoke` |
| fetcher chứng chỉ agent root | `openship.agent.root.certificate` | `GET /api/v1/openship/agent-root-certificate` | Phía OpenShip |
| kiểm tra integrity host | `openship.host.integrity.approvals` | `GET /api/v1/openship/host-integrity-approvals` | Phía OpenShip; scope do migration `20261127120000` |
| `openship-db-access-gateway` | `openship.db-access.gateway` | `GET /api/v1/db-access/grants/{id}`, `GET /column-classification?db=`, `POST /audit` | Migration `20261130120000_AddDbAccess` (client confidential, tạo không kèm secret; vai trò workload IAM). Secret đã đặt ngày 2026-12-01 qua admin-app, lưu trong `openship-access/db-access-gateway-identity`; đã kiểm `client_credentials` trả 200 với scope này. Gateway chạy trong mesh và chỉ nhận danh tính Linkerd của `micro-identityservice` |
| client tự động hoá OpenShip API | `openship.db-access.revoke` | `GET /api/v1/openship/db-access-grants/active`, `POST .../revoke` | Scope do migration `20261130130000` |

Production không chạy startup seeder: scope, permission và client mới phải đến bằng migration dữ liệu.

## 7. Database Access phần A (người dùng truy cập DB qua IdentityService)

Thiết kế gốc: `openship/docs/security/db-access-design.md` (mục 4, 7–10, 14–18, hợp đồng 16.x). Phần A là phía
IdentityService + admin-app (commit `6a34002f`, `9a91bc58`, `32f02084`, `36911bbd`, `2170e608`, `c0b3a443`, `457f24aa`,
`14941437`, `586a077d`, `8546c591`).

### 7.1 Cấu hình (`DbAccess`)

| Khoá | Production | Mặc định |
|---|---|---|
| `Enabled` | `true` | `true` |
| `GatewayUrl` | `http://db-access-gateway.openship-access.svc.cluster.local:8080` | như trên |
| `ApproverGroupKey` / `ReaderGroupKey` | `openship-db-approvers` / `openship-db-readers` | như trên |
| `ExportEnabled` | `false` | `false` |
| `PendingTtlMinutes`, `SessionTokenMinutes`, `TokenAudience`, `GatewayTimeoutSeconds` | mặc định | 60, 15, `db-access`, 45 |
| `Risk:Mode`, `StepUpScore`, `RevokeScore`, `WindowMinutes`, `PollSeconds` | `Report`, 40, 70, 60, mặc định | `Report`, 40, 70, 60, 60 |
| `Ai:Enabled`, `Ai:ApiKeyFile`, `Ai:Model`, `Ai:MaxRequestsPerHour` | không đặt (tắt) | `false`, `/etc/hishop/secrets/anthropic/api-key`, `claude-opus-5-5`, 30 |

### 7.2 Catalog, grant và phê duyệt

- Catalog database với nhãn dữ liệu ZT 2.8 và nhóm duyệt riêng tuỳ chọn `openship-db-approvers-<db>`; super admin sửa
  với MFA mới. Route `/api/v1/admin/db-access/catalog`.
- Grant: mức `read`, `read-unmasked`, `write`, `ddl`. Ma trận mục 4 (`DbAccessPolicy.Evaluate`):

| Nhãn | read | read-unmasked | write | ddl |
|---|---|---|---|---|
| public/internal | tự phục vụ cho `openship-db-readers`, người khác 1 người duyệt; ≤ 240 phút | 1; 240 | 1; 240 | break-glass, 2; 60 |
| sensitive | 1; 120 | 2; 120 | 2; 60 | break-glass, 2; 60 |
| secret | 2; 60; passkey | break-glass, 2; 30; passkey; ticket; báo Discord | 2; 30; passkey; ticket | break-glass, 2; 60; passkey; ticket; báo Discord |

- Quy tắc chung: người yêu cầu không bao giờ tự duyệt; người duyệt cần MFA ≤ 15 phút (passkey với `secret`); một grant
  một database; tối đa một grant mở cho mỗi (người, database); không tự gia hạn; 5–240 phút; yêu cầu không ai quyết
  trong 60 phút không duyệt được nữa.
- Route: `/api/v1/admin/db-access/grants` (+ `/approve`, `/reject`, `/revoke`), `/column-classification` và
  `/column-classification/changes` (bốn mắt), `/audit` (`?mine=true` cho lịch sử của chính mình).

### 7.3 Session token và BFF

- JWT `aud=db-access` chứa `sub`, `email`, `amr`, `auth_time`, `grant_id`, `db`, `level`, `export`; `exp` ≤ 15 phút và
  không quá hạn grant; ký bằng khoá công bố ở `/.well-known/jwks`.
- Token được tạo theo từng lệnh trong BFF `/api/v1/admin/db-access/grants/{grantId}/sessions/*` và không bao giờ gửi về
  trình duyệt. BFF chuyển tiếp: tạo/đóng phiên, `query` (offset 0–900, bước 100), `explain`, `schema` (`?refresh=1`),
  `cancel`, `commit`, `rollback`, `export`, `rows`, `normalize`, `stats`, `advisor`, `index-advisor`, `objects`, `ai`;
  `POST /db-access/grants/{grantId}/chart-exports`. `stats` và `index-advisor` cần extension `pg_stat_statements` và
  `HypoPG` trên Patroni (đã bật từ 2026-12-01 11:42Z); thiếu thì gateway trả `extension_missing`. Đọc leader cần lý do. Body lỗi `{error, message, sqlstate, position,
  hint, detail}` đi nguyên vẹn.
- `cancel` có thể trả `{cancelled:false}` khi cổng replica cân bằng tải sang backend khác; console báo câu lệnh sẽ dừng
  trong giới hạn 30 giây (commit `c0b3a443`).

### 7.4 Saved query / snippet, chia sẻ, biểu đồ, AI

- `/api/v1/admin/db-access/saved-queries`: tối đa 200 mỗi người, 1 000 snippet team mỗi database, 64 KB mỗi snippet;
  `visibility` `private|team`, thư mục, yêu thích (`/{id}/favorite`). Chuyển sang team cần grant đang hiệu lực trên
  database đó; snippet team chỉ hiện cho người đang có grant hiệu lực. `/{id}/share` giữ cho console cũ.
- Audit `AUTHZ_DB_ACCESS_SAVED_QUERY_CREATE/UPDATE/DELETE/SHARE/UNSHARE`, không bao giờ chứa văn bản SQL.
- Biểu đồ vẽ trong trình duyệt từ hàng đã trả (đã mask). Xuất PNG tính là xuất dữ liệu: cần cờ export của server và grant,
  audit `AUTHZ_DB_ACCESS_CHART_EXPORT` (loại, cột, số hàng, sha256 ảnh) trước khi lưu.
- Trợ lý AI (`/sessions/{id}/ai`, write/explain/fix): tắt mặc định; chỉ gửi metadata schema (cột mask chỉ theo tên),
  câu lệnh đã chuẩn hoá bởi gateway và sqlstate/message; 30 yêu cầu/giờ/người; audit chế độ, hash prompt, token, model,
  không có nội dung. Khoá API đọc từ file do Vault render.

### 7.5 Risk worker (mục 9)

`DbAccessRiskWorker` đọc dòng `record:"risk"` của db-access-gateway trong Loki (tenant `openship-access-audit`) qua query
relay, chấm điểm mỗi người trong 60 phút (cùng tín hiệu trong một phiên tính một lần, trần 100). `Report` chỉ ghi điều
sẽ làm; `Enforce` yêu cầu step-up 3.5 ở 40 và thu hồi mọi grant mở của người đó ở 70 (3.4). Mỗi quyết định là một sự
kiện `db_access_risk`, một lần cho mỗi (người, quyết định, cửa sổ), hiển thị trên trang Risk. Gateway thấy `revoked`
trong 60 giây, đóng phiên và lease.

### 7.6 admin-app

`/iam/db-access` (catalog, form yêu cầu hiển thị điều kiện mục 4, grant của tôi, hàng đợi duyệt, audit, masking) và
`/iam/db-access/console/:grantId` (CodeMirror 6, nhiều tab chung một phiên gateway, autocomplete theo schema, cây schema,
grid ảo, EXPLAIN, lịch sử, snippet, thanh giao dịch commit/rollback, đếm ngược grant: cảnh báo trước 5 phút rồi chuyển
read-only; table viewer, sơ đồ ERD, table editor cho grant write/ddl, Performance, Advisor, Suggest indexes, Objects).

## 8. Scorecard Zero Trust (ZT 3.7)

- `ZeroTrustScorecardBuilder` tính các chỉ số: `privileged_passkey_coverage`, `privileged_passkey_redundancy`,
  `mfa_coverage`, `stale_agent_devices`, `privileged_device_coverage`, `device_posture_pass_rate`,
  `silent_operator_devices`, `live_agent_root_grants`, `live_break_glass`, `overdue_access_reviews`,
  `quarterly_review_coverage`, `audit_chain_integrity`.
- API super admin: `GET /api/v1/admin/iam/zero-trust/scorecard`, `/zero-trust/access-review-inventory`; trang
  `/iam/zero-trust`, `/iam/zero-trust/access-review`, `/iam/zero-trust/devices`.
- Gauge Prometheus (meter `His.Hope.Identity`): `identity_zero_trust_metric_value`, `_metric_target`, `_metric_status`
  (green 0, amber 1, red 2), `identity_zero_trust_overall_status`, `identity_zero_trust_scorecard_timestamp_seconds`.
  Nhãn: `key`, `pillar`, `unit`. Làm mới mỗi `ZeroTrust:Scorecard:MetricsRefreshMinutes` (mặc định 5, 1–60) trừ khi
  `ZeroTrust:Scorecard:MetricsEnabled=false`; lần làm mới lỗi giữ giá trị cũ.
- Thu thập: Prometheus Agent job `openship-micro-identityservice` (repo openship
  `docker/k3s/observability/1.0.0/clients/prometheus-agent-config.yaml`), pod container `micro-identityservice`,
  cổng 5003, `/metrics`. Cảnh báo `IdentityZeroTrustScorecardRed` và `IdentityZeroTrustScorecardStale` (runbook ở repo
  openship `docs/runbooks/`).
- `HostFiltering:AllowPodAddresses=true` (production): thêm địa chỉ các interface của pod vào `AllowedHosts`, vì
  Prometheus gọi `podIP:port` và host filtering trả 400 (commit `2f2a6a66`). Tên host công khai giữ nguyên.

## 9. Thiết bị đã biết, đăng nhập lạ, number matching, "Không phải tôi"

- Migration `20261130100000_AddKnownDevices`: bảng `known_devices` thay token thiết bị tin cậy đơn lẻ. Phiên, access
  token và refresh grant gắn với thiết bị; đăng xuất thiết bị từ xa làm chúng ngừng hoạt động.
- `Security:UnfamiliarDevice:Mode` = `Off | Warn | Enforce` (mặc định và production: `Warn`, chỉ thông báo). `Enforce`:
  chỉ thiết bị tin cậy trong registry được coi là quen.
- API người dùng (dưới `/api/v1/auth`): `GET /devices`, đổi tên/xoá `/devices/{id}`, `/devices/{id}/sign-out`;
  `/sign-in-prompts` (`/{id}/approve` với số, `/{id}/deny`); `/mfa/device-approval/start`, `/poll`. Admin:
  `GET /api/v1/admin/users/{userId}/known-devices`.
- "Có phải bạn không?": trình duyệt hiện một số hai chữ số (10–99), thiết bị tin cậy chọn đúng trong 3 lựa chọn; prompt
  sống 2 phút; 3 lần từ chối thì chặn. Hoàn tất bằng `amr=device_approval` (kèm `mfa`). Không đề xuất cho tài khoản đặc
  quyền khi passkey Enforce.
- Đăng nhập từ thiết bị mới: e-mail + push (một lần mỗi thiết bị mỗi tháng trừ khi thiết bị mới hoặc đã đăng xuất), chứa
  liên kết "Không phải tôi" dùng một lần (`/Account/NotMe`, payload DataProtection có hạn, nonce trong Redis). POST kết thúc
  mọi phiên, chặn thiết bị, buộc đặt lại mật khẩu và gửi token đặt lại.
- Trang tự phục vụ `/Account/Devices` (bảo vệ CSRF) và `/account/devices` trên admin-app. Phiên bắt đầu trước khi có
  registry không hiện trong danh sách (commit `96fa1705`).
- IP thực: `CF-Connecting-IP` chỉ khi request đến từ proxy tin cậy (`ForwardedHeaders:KnownNetworks` production
  `10.42.0.0/16`, `TrustCloudflareConnectingIp=true`); quốc gia từ `CF-IPCountry`.

## 10. Hộp thư e-mail và Cloudflare Email Sending

- `ExternalProviders:Email` production: `Enabled=true`, `Provider=cloudflare`, `AccountId` (id tài khoản Cloudflare, không
  phải secret), `From`, `ApiKeySecretPath=email/cloudflare`, `ApiKeySecretKey=api_key`. Đường dẫn Vault đầy đủ (mount
  `secret`, tiền tố `Vault:SecretsPathPrefix=his-hope/identity/client-secrets`):
  `secret/data/his-hope/identity/client-secrets/email/cloudflare`, key `api_key`.
- Outbox Redis `hishop:identity:email-outbox`, tối đa 5 000 thư; vượt thì bỏ thư cũ nhất và đếm
  `identity_email_outbox_dropped_total{reason="outbox_full"}`. Request kích hoạt e-mail không chờ nhà cung cấp.
- `IdentityEmailOutboxWorker`: lỗi tạm thời đưa thư về cuối hàng với số lần thử +1 và giãn thời gian thử lại; nhà cung
  cấp chưa gửi được (ví dụ thiếu token Vault) giữ thư ở đầu hàng, không tăng số lần thử.
- Metric: `identity_email_provider_delivers` (1 = nhà cung cấp thật), `identity_email_provider_ready` (0 khi đã cấu hình
  nhưng không gửi được), `identity_email_outbox_depth`, `identity_email_sent_total`, `identity_email_outbox_dropped_total`.
- Health check `identity-email` (tag `email`, không tag `ready`): Degraded ở Production khi provider `noop`/tắt hoặc không
  gửi được; không đưa pod ra khỏi service.

## 11. Audit

- `DatabaseAuditService` và `DatabaseAuditBackgroundService` (cả batch và đường replay DLQ) cắt giá trị theo độ dài cột
  `audit_logs` (ví dụ path dài hơn 100 ký tự), để insert không thất bại và mất bản ghi (commit `511afa57`, `42fdc974`);
  bản ghi audit xem infra-audit giữ trong độ dài `resource_id` (commit `534ac651`).
- Kiểm tra tính toàn vẹn chuỗi audit và replay dead letter (commit `89ae8401`); chỉ số `audit_chain_integrity` trên
  scorecard.
- Audit hạ tầng cho super admin: `/iam/infra-audit` đọc Loki tenant `openship-access-audit` qua query relay mTLS
  (`InfraAudit:QueryRangeUrl`); trang `/iam/security` (integrity host, sudo, đăng nhập, Falco, mạng, SSH gate) và duyệt
  drift integrity.

## 12. Thay đổi OIDC liên quan (tháng 11)

- Authorization code sống 5 phút thay vì 1 (commit `6085565b`).
- Redirect loopback HTTP cho client CLI (commit `92885f27`).
- `amr` và `groups` là mảng JSON cho client OpenShip; claim `email` là một giá trị vô hướng (commit `e5155363`, `fe0bc9ec`).
- Admin thứ hai đặt mật khẩu hoặc xác minh e-mail cho người dùng (commit `f71070e1`, `854081d7`).

## 13. Chế độ lỗi

| Triệu chứng | Nguyên nhân | Xử lý |
|---|---|---|
| Warpgate/Vault/Headplane hỏi đăng nhập lại mỗi giờ | Tầng 2, đúng thiết kế | Không xử lý |
| Client đặc quyền trả `access_denied` | Người dùng chưa đăng ký MFA | Đăng ký MFA/passkey |
| 403 `step_up_required` | Không có MFA trong 15 phút, hoặc phiên rủi ro medium | Đăng nhập lại với MFA/passkey |
| 403 `passkey_step_up_required` / `passkey_required` | Tài khoản đặc quyền, passkey Enforce | Đăng nhập bằng passkey |
| 403 `risk_policy_denied` | Phiên rủi ro high trên admin-write/break-glass | Đăng nhập passkey mới (break-glass) hoặc xem `/iam/risk` |
| Console gateway nhận 404 | Người dùng không có/trùng e-mail/bị vô hiệu hoá | Kiểm tra người dùng |
| `groups` rỗng + `deniedReason` | Device posture Enforce | Báo cáo posture hoặc break-glass `zerotrust.device.exempt` |
| Scorecard stale/thiếu series | Scrape 400 do host filtering, hoặc làm mới lỗi | Mục 8, runbook scorecard |
| E-mail không đến | Thiếu token Vault, provider `noop`, outbox đầy | [runbook e-mail](../runbooks/identity-email-delivery.md) |

## 14. Cách kiểm chứng

- Cấu hình production: `appsettings.Production.json` (các mục `Security`, `OpenShip`, `DbAccess`, `HostFiltering`,
  `ExternalProviders`, `ForwardedHeaders`).
- Test tích hợp: `tests/IdentityService/IdentityService.IntegrationTests/` (`ClientMaxAuthAgeTests`,
  `StepUpAuthenticationGuardTests`, `AccessGovernanceEndpointTests`, `OpenShipConsoleAccessEndpointTests`,
  `AgentRootGrantEndpointTests`, `DbAccessEndpointTests`, `DbAccessConsoleAdvancedTests`, `AssurancePolicyMiddlewareTests`).
- Runtime: các runbook trong [cổng Identity](../README.md#runbook).

## 15. Rollback

Mỗi chế độ có giá trị an toàn hơn để lùi: `Security:RiskPolicy:Mode=Report`, `Security:PrivilegedPasskey:Mode=Warn`,
`DbAccess:Risk:Mode=Report`, `Security:UnfamiliarDevice:Mode=Warn`, bỏ một mục khỏi `Security:ClientMaxAuthAge`. Đổi
trong `appsettings.Production.json` (hoặc biến môi trường `Security__RiskPolicy__Mode`, ...), deploy IdentityService qua
OpenShip, ghi nhật ký thay đổi production (`openship/docs/security/change-log.md`). Migration dữ liệu có `Down`; không
chạy `Down` trên production khi chưa sao lưu.
