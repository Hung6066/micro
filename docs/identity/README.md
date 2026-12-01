---
title: Cổng tài liệu IdentityService và admin-app (Enterprise Production)
type: architecture
area: identity
owner: Identity (IdentityService/admin-app)
status: draft
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Cổng tài liệu IdentityService và admin-app (Enterprise Production)

Một điểm vào cho tài liệu kiến trúc, vận hành, bảo mật và quản trị của IdentityService (`src/Services/IdentityService`) và
admin-app (`admin-app`). Áp dụng cùng tiêu chuẩn với repo openship: `docs/standards/documentation-standard.md` (loại tài
liệu, front-matter bắt buộc, vòng đời `draft → approved → superseded → archived`, đặt tên, chu kỳ rà soát). Cổng chung của
hệ thống nằm ở repo openship `docs/README.md`, mục 6 (Identity).

Kiểm tra tự động (metadata, link hỏng, quá hạn rà soát, thiếu trong cổng này):

```bash
python3 scripts/docs/check_docs.py --index docs/identity/README.md --paths docs/identity --linked
```

Trạng thái: **H** = hiện hành (`approved`), **Đ** = đang triển khai (`in-progress`), **N** = nháp chờ duyệt (`draft`),
**T** = đã thay thế (`superseded`), **L** = lưu trữ (`archived`). **H** chỉ khi có bằng chứng người khác người viết đã duyệt
(ADR ghi `Accepted`); tài liệu chưa có bằng chứng đó là **N**. Cổng chung của repo micro: `docs/README.md`. Mọi thay đổi production ghi vào nhật ký thay đổi của repo openship
(`docs/security/change-log.md`). Tài liệu chỉ ghi vai trò, đường dẫn Vault và tên khoá cấu hình; không ghi giá trị secret,
e-mail hay tên người.

## Bắt đầu theo vai trò

| Bạn là | Đọc trước |
|---|---|
| Người trực sự cố | [Ứng phó sự cố bảo mật](../operations/security-incident-response.md), [sổ tay ứng phó sự cố](../operations/incident-response.md), [đăng nhập phân tầng và step-up](runbooks/tiered-auth-step-up.md), [thu hồi phiên khi nghỉ việc](runbooks/leaver-session-revocation.md), mục 4 (runbook cảnh báo) |
| Kiểm toán / Pháp chế / DPO | [Kiến trúc bảo mật tháng 11](architecture/identity-security-architecture.md), [ADR 015: chính sách AAL](../adr/015-nist-aal-assurance-policy.md), [audit bảo mật IdentityService](../security/identity-service-audit.md), [break-glass và truy cập console](runbooks/openship-console-access.md) |
| Kỹ sư mới (vận hành) | [ADR 013: OpenIddict](../adr/013-openiddict-identity-service.md), [tài liệu hệ thống toàn diện](../architecture/identity-service-complete-guide.vi.md), [kiến trúc bảo mật tháng 11](architecture/identity-security-architecture.md), [runbook OIDC](../runbooks/identity-service-oidc.md) |
| Phát triển ứng dụng tích hợp Identity | [OIDC cho frontend/mobile](../integration/identity-oidc-frontend-mobile-security.md), [đối tác OIDC bên ngoài](../integration/oidc-external-partner.md), [fine-grained RBAC](../integration/fine-grained-rbac-flow.vi.md), [chuẩn quyền giữa microservice](../integration/service-authorization-and-demo-data.vi.md) |
| Người duyệt Database Access | [Database Access phần A](runbooks/db-access-operations.md) |

## 1. Quản trị, chính sách và tiêu chuẩn (`governance`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Ứng phó sự cố bảo mật (OPS-SECIR-001)](../operations/security-incident-response.md) | policy | N |
| [Chuẩn test và validation Identity](../integration/identity-test-standardization.vi.md) | standard | N |
| [Chuẩn đặt tên Identity Workbench](../integration/identity-workbench-naming-standard.vi.md) | standard | N |
| [Chuẩn quyền và dữ liệu liên kết giữa microservice](../integration/service-authorization-and-demo-data.vi.md) | standard | N |
| [Admin UI action contract](../architecture/admin-ui-action-contract.md) | standard | N |
| [Admin page baseline](../development/admin-page-conventions.md) | standard | N |
| [Định dạng báo cáo device posture (ZT 2.3)](../security/device-posture-report-format.md) | standard | N |
| [Kế hoạch khắc phục hardening Identity](../identity-hardening-remediation-plan.md) | plan | Đ |
| [Kế hoạch hợp nhất Identity Workbench](../integration/identity-workbench-unification-plan.vi.md) | plan | Đ |
| [Live integration gates](../runbooks/identity-live-gates.md) | plan | Đ |
| [Lộ trình ngừng legacy auth (sunset 2028-01-01)](../runbooks/legacy-auth-deprecation.md) | plan | Đ |

## 2. Kiến trúc (`architecture`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Kiến trúc bảo mật IdentityService (tháng 11/2026): đăng nhập phân tầng, rủi ro, console, break-glass, nghỉ việc, client workload, Database Access, scorecard, thiết bị, e-mail](architecture/identity-security-architecture.md) | architecture | N |
| [ADR 013: OpenIddict OAuth2/OIDC](../adr/013-openiddict-identity-service.md) | architecture | H |
| [ADR 013: kiến trúc BFF](../adr/013-bff-architecture.md) | architecture | H |
| [ADR 015: chính sách NIST AAL](../adr/015-nist-aal-assurance-policy.md) | architecture | H |
| [ADR 006: RBAC theo permission](../adr/006-permission-based-rbac.md) | architecture | H |
| [ADR 010: quản lý token trên Redis](../adr/010-redis-backed-token-management.md) | architecture | H |
| [Tài liệu hệ thống Identity toàn diện](../architecture/identity-service-complete-guide.vi.md) | architecture | N |
| [Mô hình vận hành enterprise của Identity](../architecture/identity-service-enterprise-operating-model.vi.md) | architecture | N |
| [MFA thích ứng ưu tiên passkey](../security/adaptive-passkey-first-mfa.md) | architecture | N |
| [Workload identity lai (Kubernetes, SPIRE)](../security/hybrid-workload-identity.md) | architecture | N |
| [SPIRE trong K3s](../security/k3s-spire-workload-identity.md) | architecture | N |
| [OIDC và bảo mật frontend/mobile](../integration/identity-oidc-frontend-mobile-security.md) | architecture | N |
| [Information architecture Identity trên admin-app](../integration/admin-app-identity-information-architecture.vi.md) | architecture | N |
| [Tích hợp Identity P0–P2](../integration/identity-p0-p2-integration.vi.md) | architecture | N |
| [Fine-grained RBAC: kiến trúc, flow, vận hành](../integration/fine-grained-rbac-flow.vi.md) | architecture | N |

## 3. Runbook

<a id="runbook"></a>

| Tài liệu | Loại | TT |
|---|---|---|
| [Đăng nhập phân tầng, step-up, chính sách rủi ro](runbooks/tiered-auth-step-up.md) | runbook | N |
| [Truy cập console OpenShip qua nhóm IAM và break-glass bốn mắt](runbooks/openship-console-access.md) | runbook | N |
| [Thu hồi phiên khi nghỉ việc (HR, SCIM, admin, LDAP)](runbooks/leaver-session-revocation.md) | runbook | N |
| [Database Access phần A](runbooks/db-access-operations.md) | runbook | N |
| [E-mail bảo mật (outbox + Cloudflare Email Sending)](runbooks/identity-email-delivery.md) | runbook | N |
| [Scorecard Zero Trust và scrape `/metrics`](runbooks/zero-trust-scorecard.md) | runbook | N |
| [Thiết bị đã biết, number matching, "Không phải tôi"](runbooks/known-devices-and-not-me.md) | runbook | N |
| [Runbook OIDC](../runbooks/identity-service-oidc.md) | runbook | N |
| [Secret bảo mật Identity trên production](../operations/identity-security-secrets.md) | runbook | N |
| [Scale Identity theo từng nấc](../operations/identity-scale-migration-runbook.vi.md) | runbook | N |
| [Tích hợp external gates](../runbooks/identity-external-integrations.vi.md) | runbook | N |
| [Tích hợp đối tác OIDC bên ngoài](../integration/oidc-external-partner.md) | runbook | N |
| [Lộ credential](../runbooks/credential-exposure-response.md) | runbook | N |
| [Sổ tay ứng phó sự cố (OPS-IRP-001)](../operations/incident-response.md) | runbook | N |

## 4. Runbook cảnh báo (`alert-runbook`)

| Cảnh báo | Runbook |
|---|---|
| `IdentityZeroTrustScorecardRed`, `IdentityZeroTrustScorecardStale` | Repo openship `docs/runbooks/<AlertName>.md`; phía IdentityService: [scorecard](runbooks/zero-trust-scorecard.md) |
| `TokenIssueLatencyHigh`, `LoginSuccessRateLow`, `IntrospectionLatencyHigh`, `VaultUnhealthy` | [Identity SLO runbook](../runbooks/identity-slo-runbook.md) (runbook, N) |
| Đăng nhập thất bại tăng đột biến / khoá tài khoản | [Brute force](../runbooks/brute-force.md) (runbook, N) |
| Lộ hoặc trộm JWT, cần thu hồi token | [Token theft](../runbooks/token-theft.md) (runbook, N) |

## 5. Hồ sơ và bằng chứng (`record`)

| Hồ sơ | Nội dung |
|---|---|
| [Audit bảo mật IdentityService (2026-07-29)](../security/identity-service-audit.md) | 18 phát hiện; tiến độ trong kế hoạch hardening |
| [Trạng thái triển khai Identity Control Plane (cập nhật 2026-11-03)](../integration/identity-control-plane-implementation-status.vi.md) | Bằng chứng theo phần |
| [Đánh giá tích hợp Identity với admin-app (2026-08-15)](../integration/identity-service-admin-app-coverage-assessment.vi.md) | Ảnh chụp mức bao phủ |
| [Session trên VIP local (đã sửa)](../operations/local-auth-session-troubleshooting.vi.md) | Sự cố cookie domain môi trường local |
| Audit trong IdentityService (`audit_logs`, chuỗi hash) | Bằng chứng runtime của break-glass, grant, vô hiệu hoá người dùng |

## 6. Đã thay thế và lưu trữ

| Tài liệu | TT | Thay bằng / lý do |
|---|---|---|
| [ADR 012: JWT ký RSA bất đối xứng](../adr/012-jwt-asymmetric-rsa-signing.md) | T | [ADR 013: OpenIddict](../adr/013-openiddict-identity-service.md) (ADR 013 ghi "Supersedes ADR 012") |
| [Workload identity production trên Docker Compose](../security/production-workload-identity-compose.md) | L | Production chạy trên K3s do OpenShip quản lý, IdentityService dùng Vault Kubernetes auth (`Vault:AuthMethod=kubernetes`, `AllowStaticToken=false` trong `appsettings.Production.json`); Compose không còn là topology production |
| [Migration mật khẩu admin Identity](../operations/identity-admin-secret-migration.vi.md) | L | Quy trình một lần cho môi trường VIP trước OpenShip, dựa vào `Persistence__RunMigrationsOnStartup` và reset bootstrap admin. Production nay chỉ chạy migration qua persistence job (không startup seeder) và admin thứ hai đặt mật khẩu qua `PUT /api/v1/admin/users/{id}/password` (commit `f71070e1`) |
| [Review authorization và shared foundation (2026-07-30)](../research/2026-07-30-authorization-microservices-shared-foundation-review.md), [workload identity không credential tĩnh](../research/2026-08-03-workload-identity-zero-static-secret-architecture.vi.md), [năng lực Authentik](../research/2026-08-12-identity-service-authentik-enterprise-capability-assessment.vi.md), [chuẩn hoá theo IAM bigtech](../research/2026-08-14-bigtech-identity-control-plane-standardization.vi.md), [sẵn sàng production enterprise](../research/2026-08-14-identity-service-enterprise-production-readiness.vi.md) | L | Nghiên cứu, không ràng buộc |
| `docs/superpowers/specs/` và `docs/superpowers/plans/` (Identity, 2026-07-23 → 2026-11-01) | L | Spec/plan theo đợt của công cụ phát triển; ngoài phạm vi quản trị tài liệu (bỏ qua bởi checker) |

## 7. Ghi chú rà soát (chưa kiểm lại với mã nguồn)

`last_reviewed` của các tài liệu cũ là ngày git thay đổi cuối cùng của file; trạng thái được giữ khi chưa chắc. Cần owner
rà soát:

| Tài liệu | Điểm cần kiểm |
|---|---|
| [Runbook OIDC](../runbooks/identity-service-oidc.md) | Preflight tìm `Vault__RoleId`/`Vault__SecretId` (AppRole) trong deployment `identity-service` namespace `his-hope`; production hiện dùng Vault Kubernetes auth và chạy trong namespace project OpenShip. Câu "Vault transit 30-day auto-rotation" chưa kiểm |
| [Secret bảo mật Identity](../operations/identity-security-secrets.md) | Đường dẫn `secret/data/his-hope/identity-service/...` và `SecretProviderClass identity-service-secrets` chưa đối chiếu với cụm hiện tại; client secret production dùng tiền tố `his-hope/identity/client-secrets` (gồm `email/cloudflare`, xem kiến trúc mục 10) |
| [ADR 013: OpenIddict](../adr/013-openiddict-identity-service.md) | "gRPC introspection" và các manifest `k8s/base`, `k8s/vault` được nêu là điểm triển khai; production triển khai qua OpenShip |
| [SPIRE trong K3s](../security/k3s-spire-workload-identity.md) | Viết cho cụm K3s trước OpenShip; IdentityService production dùng Vault Kubernetes auth. Chưa xác minh SPIRE còn chạy |
| [Tài liệu hệ thống toàn diện](../architecture/identity-service-complete-guide.vi.md), [mô hình vận hành](../architecture/identity-service-enterprise-operating-model.vi.md), [MFA ưu tiên passkey](../security/adaptive-passkey-first-mfa.md) | Viết tháng 7–8; chưa có thay đổi tháng 11 (passkey Enforce, number matching, Tầng 2/3, rủi ro). Bổ sung đã nằm trong [kiến trúc tháng 11](architecture/identity-security-architecture.md) |
| [Kế hoạch hardening](../identity-hardening-remediation-plan.md), [kế hoạch Workbench](../integration/identity-workbench-unification-plan.vi.md), [live gates](../runbooks/identity-live-gates.md), [external integrations](../runbooks/identity-external-integrations.vi.md) | Trạng thái mục/gate là của tháng 8; cần đánh dấu xong hoặc chuyển `superseded`/`archived` |
| [Scale Identity](../operations/identity-scale-migration-runbook.vi.md) | Chưa đối chiếu với hạ tầng hiện tại |
| [Ứng phó sự cố bảo mật](../operations/security-incident-response.md) | Tự ghi "Confidential" nên gắn `sensitive`; kiểm tra không có tên/e-mail người cụ thể |
| [Lộ trình legacy auth](../runbooks/legacy-auth-deprecation.md) | Sunset 2028-01-01; xác nhận các route legacy vẫn trả header `Deprecation`/`Sunset` |
