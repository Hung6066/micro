# Cổng tài liệu micro / His.Hope (Enterprise Production)

Một điểm vào cho toàn bộ tài liệu kiến trúc, vận hành, bảo mật, dữ liệu và phát triển của repo `micro` (các microservice
His.Hope, IdentityService, admin-app, Manufacturing, các ứng dụng frontend/mobile). Áp dụng cùng tiêu chuẩn với repo openship:
`docs/standards/documentation-standard.md` (loại tài liệu, front-matter bắt buộc, vòng đời, đặt tên, chu kỳ rà soát). Cổng
chung của hệ thống nằm ở repo openship `docs/README.md`; tài liệu IdentityService/admin-app có cổng riêng:
[cổng tài liệu Identity](identity/README.md).

Kiểm tra tự động (metadata, link hỏng, quá hạn rà soát, thiếu trong cổng này):

```bash
python3 scripts/docs/check_docs.py --strict
```

Trạng thái: **H** = hiện hành (`approved`), **Đ** = đang triển khai (`in-progress`), **N** = nháp chờ duyệt (`draft`),
**T** = đã thay thế (`superseded`), **L** = lưu trữ (`archived`). Chỉ gắn **H** khi có bằng chứng người khác người viết đã
duyệt (ADR ghi `Accepted` trong thân, hoặc hồ sơ review); còn lại là **N** cho tới khi owner duyệt. `last_reviewed` của tài
liệu cũ là ngày git thay đổi cuối cùng của file, chưa phải ngày rà soát nội dung. Mọi thay đổi production ghi vào nhật ký thay
đổi của repo openship (`docs/security/change-log.md`). Tài liệu chỉ ghi vai trò, đường dẫn Vault và tên khoá cấu hình; không
ghi giá trị secret, e-mail hay tên người.

## Bắt đầu theo vai trò

| Bạn là | Đọc trước |
|---|---|
| Người trực sự cố | [Sổ tay ứng phó sự cố](operations/incident-response.md), [ứng phó sự cố bảo mật](operations/security-incident-response.md), [hướng dẫn on-call](operations/on-call-guide.md), [runbook cảnh báo](runbooks/alert-runbooks.md), mục 7 |
| Kiểm toán / Pháp chế / DPO | [Tuân thủ HIPAA](security/hipaa-compliance.md), [audit bảo mật IdentityService](security/identity-service-audit.md), [cổng tài liệu Identity](identity/README.md), mục 11 (hồ sơ) |
| Kỹ sư mới (vận hành) | [Tổng quan kiến trúc His.Hope](architecture.md), [ADR 001](adr/001-microservices-clean-architecture.md), [hợp đồng runtime thống nhất](operations/unified-runtime-contract.md), [observability production](operations/observability-production.md) |
| Kỹ sư phát triển | [Hướng dẫn phát triển](development/development-guide.md), [tiêu chuẩn coding](development/coding-standards.md), [hướng dẫn tạo microservice](architecture/microservice-development-guide.vi.md), [REST API](api/rest-api-reference.md) |
| Phát triển tích hợp Identity | [Cổng tài liệu Identity](identity/README.md), [OIDC cho frontend/mobile](integration/identity-oidc-frontend-mobile-security.md), [fine-grained RBAC](integration/fine-grained-rbac-flow.vi.md) |
| Manufacturing / Nacoms | [Bộ tài liệu Nacoms Manufacturing](architecture/nacoms-manufacturing/README.vi.md), mục 9 |

## 1. Quản trị, chính sách và tiêu chuẩn (`governance`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Tuân thủ HIPAA](security/hipaa-compliance.md) | policy | N |
| [Ứng phó sự cố bảo mật (OPS-SECIR-001)](operations/security-incident-response.md) | policy | N |
| [Chính sách SLO và error budget](operations/slo-error-budget-policy.md) | policy | N |
| [Chính sách phát hành shared platform](architecture/shared-platform-release-policy.md) | policy | N |
| [Checklist onboarding BAA](security/BAA-ONBOARDING-CHECKLIST.md) | standard | N |
| [Mẫu post-mortem](operations/postmortem-template.md) | standard | N |
| [Quản trị shared package](architecture/shared-package-governance.md) | standard | N |
| [Hợp đồng runtime thống nhất](operations/unified-runtime-contract.md) | standard | N |
| [Chuẩn regionalization](architecture/regionalization-standard.md) | standard | N |

## 2. Kiến trúc nền tảng và ADR (`platform`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Tổng quan kiến trúc His.Hope](architecture.md) | architecture | N |
| [ADR 001: microservices với Clean Architecture](adr/001-microservices-clean-architecture.md) | architecture | H |
| [ADR 004: gRPC cho giao tiếp đồng bộ giữa service](adr/004-grpc-sync-inter-service.md) | architecture | H |
| [ADR 005: RabbitMQ với outbox cho event bất đồng bộ](adr/005-rabbitmq-outbox-async-events.md) | architecture | H |
| [ADR 014: chuẩn hoá frontend theo admin-app (Proposed)](adr/014-frontend-standardization.md) | architecture | N |
| [ADR 016 (agent): agent harness lai .NET 8](architecture-decisions/adr-016-agent-harness.md) | architecture | H |
| [Backend shared foundation](architecture/backend-shared-foundation.vi.md) | architecture | N |
| [Ranh giới shared platform package](architecture/shared-platform-packages.md) | architecture | N |
| [Luồng runtime end-to-end](architecture/end-to-end-runtime-flow.vi.md) | architecture | N |
| [Event-driven ở quy mô production](architecture/event-driven-production-scale.md) | architecture | N |
| [Saga workflow production](integration/saga-workflows.vi.md) | architecture | N |
| [Reliable platform P0–P2](architecture/reliable-platform-p0-p2.vi.md) | architecture | N |
| [Notification: mobile push và in-app](architecture/notification-push-in-app.md) | architecture | N |
| [Hợp đồng observability production](operations/observability-production.md) | architecture | N |
| [GlitchTip và OpenTelemetry cho mobile](operations/glitchtip-otlp-mobile.md) | architecture | N |
| [Lộ trình enterprise](enterprise-roadmap.md) | plan | N |
| [Azure Phase 0: kế hoạch bốn tuần](runbooks/azure-phase0-four-week.md) | plan | N |

## 3. Identity (IdentityService, admin-app)

Cổng riêng, cùng tiêu chuẩn: [cổng tài liệu Identity](identity/README.md) (architecture, N) — vai trò, runbook cảnh báo, ghi chú
rà soát riêng của Identity. Danh sách đầy đủ:

| Tài liệu | Loại | TT |
|---|---|---|
| [Kiến trúc bảo mật IdentityService (tháng 11/2026)](identity/architecture/identity-security-architecture.md) | architecture | N |
| [ADR 006: RBAC theo permission](adr/006-permission-based-rbac.md) | architecture | H |
| [ADR 010: quản lý token trên Redis](adr/010-redis-backed-token-management.md) | architecture | H |
| [ADR 013: kiến trúc BFF](adr/013-bff-architecture.md) | architecture | H |
| [ADR 013: OpenIddict OAuth2/OIDC](adr/013-openiddict-identity-service.md) | architecture | H |
| [ADR 015: chính sách NIST AAL](adr/015-nist-aal-assurance-policy.md) | architecture | H |
| [ADR 016: mô hình tenant tập đoàn trên Azure Phase 0](adr/016-conglomerate-tenant-model-azure.md) | architecture | H |
| [ADR 017: customer tenant, hỗ trợ cross-tenant, portal class](adr/017-customer-tenant-type.md) | architecture | H |
| [Tài liệu hệ thống Identity toàn diện](architecture/identity-service-complete-guide.vi.md) | architecture | N |
| [Mô hình vận hành enterprise của Identity](architecture/identity-service-enterprise-operating-model.vi.md) | architecture | N |
| [Information architecture Identity trên admin-app](integration/admin-app-identity-information-architecture.vi.md) | architecture | N |
| [Fine-grained RBAC: kiến trúc, flow, vận hành](integration/fine-grained-rbac-flow.vi.md) | architecture | N |
| [OIDC và bảo mật frontend/mobile](integration/identity-oidc-frontend-mobile-security.md) | architecture | N |
| [Tích hợp Identity P0–P2](integration/identity-p0-p2-integration.vi.md) | architecture | N |
| [MFA thích ứng ưu tiên passkey](security/adaptive-passkey-first-mfa.md) | architecture | N |
| [Workload identity lai](security/hybrid-workload-identity.md) | architecture | N |
| [SPIRE trong K3s](security/k3s-spire-workload-identity.md) | architecture | N |
| [Ma trận permission](api/permissions-matrix.md) | architecture | N |
| [Admin UI action contract](architecture/admin-ui-action-contract.md) | standard | N |
| [Admin page baseline](development/admin-page-conventions.md) | standard | N |
| [Chuẩn test và validation Identity](integration/identity-test-standardization.vi.md) | standard | N |
| [Chuẩn đặt tên Identity Workbench](integration/identity-workbench-naming-standard.vi.md) | standard | N |
| [Chuẩn quyền và dữ liệu liên kết giữa microservice](integration/service-authorization-and-demo-data.vi.md) | standard | N |
| [Định dạng báo cáo device posture](security/device-posture-report-format.md) | standard | N |
| [Kế hoạch khắc phục hardening Identity](identity-hardening-remediation-plan.md) | plan | Đ |
| [Kế hoạch hợp nhất Identity Workbench](integration/identity-workbench-unification-plan.vi.md) | plan | Đ |
| [Live integration gates](runbooks/identity-live-gates.md) | plan | Đ |
| [Lộ trình ngừng legacy auth](runbooks/legacy-auth-deprecation.md) | plan | Đ |
| [Conglomerate software-first: kế hoạch bốn tuần](runbooks/conglomerate-software-first-four-week.md) | plan | N |
| [Đăng nhập phân tầng, step-up, chính sách rủi ro](identity/runbooks/tiered-auth-step-up.md) | runbook | N |
| [Truy cập console OpenShip qua nhóm IAM và break-glass](identity/runbooks/openship-console-access.md) | runbook | N |
| [Thu hồi phiên khi nghỉ việc](identity/runbooks/leaver-session-revocation.md) | runbook | N |
| [E-mail bảo mật của IdentityService](identity/runbooks/identity-email-delivery.md) | runbook | N |
| [Scorecard Zero Trust và scrape `/metrics`](identity/runbooks/zero-trust-scorecard.md) | runbook | N |
| [Thiết bị đã biết và "Không phải tôi"](identity/runbooks/known-devices-and-not-me.md) | runbook | N |
| [Runbook OIDC](runbooks/identity-service-oidc.md) | runbook | N |
| [Identity SLO runbook](runbooks/identity-slo-runbook.md) | runbook | N |
| [Secret bảo mật Identity trên production](operations/identity-security-secrets.md) | runbook | N |
| [Scale Identity theo từng nấc](operations/identity-scale-migration-runbook.vi.md) | runbook | N |
| [Tích hợp external gates](runbooks/identity-external-integrations.vi.md) | runbook | N |
| [Tích hợp đối tác OIDC bên ngoài](integration/oidc-external-partner.md) | runbook | N |
| [Pilot customer tenant](runbooks/customer-tenant-pilot.md) | runbook | N |
| [Onboard và offboard khách hàng ngoài (customer tenant)](operations/customer-tenant-onboarding.vi.md) | runbook | N |

## 4. Bảo mật (`security`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Hợp đồng bảo mật API](security/api-security-contract.md) | standard | N |
| [Gate bảo mật độc lập](security/independent-security-gates.md) | standard | N |
| [Checklist vận hành bảo mật production](security/production-security-ops-checklist.md) | standard | N |
| [ADR 007: image distroless](adr/007-distroless-container-images.md) | architecture | H |
| [ADR 011: pin image theo digest](adr/011-image-digest-pinning.md) | architecture | H |
| [Nền tảng Vault secrets dùng chung](architecture/shared-vault-secrets.vi.md) | architecture | N |
| [Audit trail HIPAA ở tầng BFF](compliance/hipaa-bff-audit.md) | architecture | N |
| [Hardening frontend enterprise (admin-app, mobile-app)](security/frontend-enterprise-hardening.md) | architecture | N |
| [Phạm vi bàn giao đánh giá độc lập](security/independent-assessment-scope.md) | plan | N |
| [Kế hoạch kiểm thử xâm nhập IdentityService](security/penetration-test-plan.md) | plan | N |
| [Kế hoạch pentest cách ly tenant (khách hàng ngoài)](security/tenant-isolation-pentest-plan.vi.md) | plan | N |
| [Ký image bằng Cosign](security/cosign-image-signing.md) | runbook | N |
| [Gói bàn giao bằng chứng đánh giá bảo mật độc lập](operations/security-assessment-evidence-handoff.vi.md) | runbook | N |
| [Lộ credential](runbooks/credential-exposure-response.md) | runbook | N |
| [Brute force (đăng nhập thất bại tăng, khoá tài khoản)](runbooks/brute-force.md) | runbook | N |
| [Trộm token (JWT, thu hồi token)](runbooks/token-theft.md) | runbook | N |
| [Rò rỉ PHI (đọc hàng loạt, truy vấn audit trail)](runbooks/phi-exfiltration.md) | runbook | N |
| [Vault PKI cho Harbor nội bộ](runbooks/vault-pki-harbor.vi.md) | runbook | N |
| [Vault persistent trên Compose local](operations/vault-compose-persistent.md) | runbook | N |

## 5. K3s, host và triển khai (`k3s`, `host`)

| Tài liệu | Loại | TT |
|---|---|---|
| [ADR 003: Linkerd thay cho Istio](adr/003-linkerd-over-istio.md) | architecture | H |
| [ADR 008: network policy nhiều lớp (Cilium + K8s)](adr/008-defense-in-depth-network-policies.md) | architecture | H |
| [Technical guide K3s cho developer](architecture/k3s-developer-technical-guide.vi.md) | architecture | N |
| [Production gates: image integrity, Vault CSI, backup CNPG](architecture/production-gates.md) | architecture | N |
| [Production HA: SPIRE và PostgreSQL trên K3s](architecture/production-ha-spire-k3s.md) | architecture | N |
| [Vận hành observability bằng Ansible](architecture/observability-ansible-operations.vi.md) | architecture | N |
| [Load balancer HA bên ngoài cho K3s](operations/k3s-external-load-balancer.vi.md) | architecture | N |
| [Observability K3s](operations/k3s-observability.md) | architecture | N |
| [Lộ trình nâng cấp K3s lên production enterprise](architecture/k3s-enterprise-production-upgrade.vi.md) | plan | N |
| [Di chuyển K3s sang GKE](operations/k3s-to-gke-migration.md) | plan | N |
| [Hướng dẫn triển khai production (OPS-DEPLOY-001)](operations/deployment-guide.md) | runbook | N |
| [Triển khai trên K3s (OPS-DEPLOY-002)](operations/k3s-deployment.md) | runbook | N |
| [Triển khai và vận hành K3s production](operations/k3s-production-deployment-runbook.vi.md) | runbook | N |
| [K3s production orchestrator](operations/k3s-production-orchestrator.vi.md) | runbook | N |
| [Linkerd service mesh](linkerd-guide.md) | runbook | N |
| [Bootstrap Argo CD cho GitOps](runbooks/argocd-bootstrap.vi.md) | runbook | N |
| [Harbor HTTPS công khai](runbooks/harbor-public-https.vi.md) | runbook | N |
| [Shared CSI storage cho K3s](runbooks/shared-storage-csi-viettel.vi.md) | runbook | N |
| [Rollout backup agent K3s](runbooks/k3s-backup-agent-rollout.vi.md) | runbook | N |
| [Xoay khoá mã hoá Secret K3s](runbooks/k3s-secrets-encryption-rotation.vi.md) | runbook | N |
| [Các gate DevSecOps còn lại](runbooks/k3s-devsecops-remaining-gates.vi.md) | runbook | N |
| [Rollback release K3s](runbooks/k3s-release-rollback.vi.md) | runbook | N |
| [Deploy lỗi và rollback](runbooks/failed-deployment-rollback.md) | runbook | N |
| [Diễn tập DR control-plane và application](runbooks/dr-control-plane-application.vi.md) | runbook | N |
| [OOM kill](runbooks/oom-kill.md) | runbook | N |

## 6. Dữ liệu (`data`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Chuẩn database dùng chung](architecture/database-lifecycle-standard.vi.md) | standard | N |
| [Mẫu attestation storage production](operations/production-storage-attestation-template.vi.md) | standard | N |
| [ADR 002: CockroachDB đa vùng](adr/002-cockroachdb-global-multi-region.md) | architecture | H |
| [ADR 009: row-level security qua view (đã thay bằng ADR 019)](adr/009-row-level-security-views.md) | architecture | T |
| [ADR 018: tier đặt tenant (shared mặc định, dedicated tuỳ chọn)](adr/018-tenant-placement-tier.md) | architecture | H |
| [ADR 019: Postgres RLS là lớp chặn thứ hai cho cách ly tenant (Proposed)](adr/019-postgres-rls-tenant-isolation.md) | architecture | N |
| [Chiến lược backup CNPG: Azure chính, MinIO phụ](operations/cnpg-azure-minio-backup-strategy.vi.md) | architecture | N |
| [Ma trận backup production](operations/full-production-backup-matrix.vi.md) | architecture | N |
| [Lộ trình chuẩn hoá database, performance, scale](architecture/database-platform-roadmap.vi.md) | plan | N |
| [Database Access phần A (IdentityService + admin-app)](identity/runbooks/db-access-operations.md) | runbook | N |
| [Database platform runbook](operations/database-platform-runbook.vi.md) | runbook | N |
| [Hardening bảo mật database và storage](operations/database-storage-security-hardening-runbook.vi.md) | runbook | N |
| [Kế hoạch disaster recovery (OPS-DR-001)](operations/disaster-recovery.md) | runbook | N |
| [Backup và migration PVC](operations/pvc-backup-migration.vi.md) | runbook | N |
| [Backup observability production](operations/observability-backup.vi.md) | runbook | N |
| [Onboard tenant tier dedicated](runbooks/tenant-placement-dedicated-tier.md) | runbook | N |
| [Chuyển dữ liệu một khách từ DB shared sang DB dedicated](runbooks/tenant-move-shared-to-dedicated.vi.md) | runbook | N |
| [Rollout RLS theo tenant (ADR 019 P2)](runbooks/tenant-rls-rollout.vi.md) | runbook | N |
| [CockroachDB node down, replication lag](runbooks/crdb-failure.md) | runbook | N |
| [RabbitMQ lỗi](runbooks/rabbitmq-failure.md) | runbook | N |
| [Redis lỗi](runbooks/redis-failure.md) | runbook | N |

## 7. Vận hành nền tảng (`platform`)

| Tài liệu | Loại | TT |
|---|---|---|
| [Sổ tay ứng phó sự cố (OPS-IRP-001)](operations/incident-response.md) | runbook | N |
| [Hướng dẫn on-call](operations/on-call-guide.md) | runbook | N |
| [Runbook cảnh báo His.Hope (nhiều cảnh báo)](runbooks/alert-runbooks.md) | runbook | N |
| [Error response](runbooks/error-response-runbook.md) | runbook | N |
| [Service unavailable (liveness lỗi, pod crash)](runbooks/service-unavailable.md) | runbook | N |
| [Độ trễ cao (p99 > 500 ms)](runbooks/high-latency.md) | runbook | N |
| [Alertmanager notification E2E](runbooks/alertmanager-e2e.vi.md) | runbook | N |
| [Monitoring và observability (OPS-MON-001)](operations/monitoring-guide.md) | runbook | N |
| [Hoạch định năng lực](operations/capacity-planning.md) | runbook | N |
| [Kiểm chứng scale, failover và DR](operations/scale-failover-dr-runbook.vi.md) | runbook | N |
| [Triển khai mobile](operations/mobile-deployment.md) | runbook | N |
| [BFF: vận hành](runbooks/bff-migration-complete.md) | runbook | N |
| [BFF: rollout canary](runbooks/bff-canary-rollout.md) | runbook | N |
| [BFF: checklist sẵn sàng production](production/bff-readiness-checklist.md) | standard | N |
| [BFF SLO](slo/bff-slo.md) | standard | N |
| [Dashboard BFF SLO](slo/dashboard-bff-slo.md) | standard | N |

Micro chưa có runbook cảnh báo dạng `docs/runbooks/<AlertName>.md`; cảnh báo Identity xem cổng Identity mục 4, các cảnh báo
chung xem [runbook cảnh báo His.Hope](runbooks/alert-runbooks.md).

## 8. Phát triển ứng dụng, API và công cụ agent

| Tài liệu | Loại | TT |
|---|---|---|
| [Tiêu chuẩn coding](development/coding-standards.md) | standard | N |
| [Hướng dẫn đóng góp](development/CONTRIBUTING.md) | standard | N |
| [Hướng dẫn tạo và mở rộng microservice](architecture/microservice-development-guide.vi.md) | standard | N |
| [Quản lý lỗi (DEV-ERR-001)](dev/error-management-guide.md) | standard | N |
| [Hướng dẫn phát triển](development/development-guide.md) | runbook | N |
| [Quy trình release](development/release-process.md) | runbook | N |
| [Cấu hình E2E theo môi trường](runbooks/e2e-environment.vi.md) | runbook | N |
| [Input E2E có xác thực trên GitHub Actions](runbooks/github-actions-protected-e2e.md) | runbook | N |
| [REST API](api/rest-api-reference.md) | architecture | N |
| [gRPC API](api/grpc-api-reference.md) | architecture | N |
| [FHIR R4 API](api/fhir-api-reference.md) | architecture | N |
| [Domain events](api/events-reference.md) | architecture | N |
| [BFF endpoints](api/bff-endpoints.md) | architecture | N |
| [Agent harness: hướng dẫn developer](dev/agent-harness-guide.md) | architecture | N |
| [Agent harness: quyết định Temporal](dev/agent-harness-temporal-decision.md) | architecture | N |
| [Agent harness: runbook vận hành](dev/agent-harness-runbook.md) | runbook | N |
| [Hướng dẫn dùng agent](dev/agent-usage-guide.md) | runbook | N |
| [Hướng dẫn dùng MCP](dev/mcp-usage-guide.md) | runbook | N |
| [Evalview: regression test cho agent](dev/evalview-setup.md) | runbook | N |

## 9. Manufacturing (Nacoms)

| Tài liệu | Loại | TT |
|---|---|---|
| [Bộ tài liệu Nacoms Manufacturing](architecture/nacoms-manufacturing/README.vi.md) | architecture | N |
| [Glossary Nacoms Manufacturing](architecture/nacoms-manufacturing/CONTEXT.md) | architecture | N |
| [Operating model Nacoms: kiến trúc và lộ trình](architecture/nacoms-manufacturing-operating-model-implementation.vi.md) | architecture | N |
| [Manufacturing Service: microservice và Clean Architecture](architecture/manufacturing-service-clean-architecture.vi.md) | architecture | N |
| [01 R&D và công thức](architecture/nacoms-manufacturing/01-rd-cong-thuc.vi.md) | architecture | N |
| [02 Thu mua và nguyên liệu](architecture/nacoms-manufacturing/02-thu-mua-nguyen-lieu.vi.md) | architecture | N |
| [03 Kho, tồn và truy xuất](architecture/nacoms-manufacturing/03-kho-truy-xuat.vi.md) | architecture | N |
| [04 Sản xuất: sơ chế, sấy, đóng gói](architecture/nacoms-manufacturing/04-san-xuat-so-che-say-dong-goi.vi.md) | architecture | N |
| [05 Máy móc và bảo trì](architecture/nacoms-manufacturing/05-may-moc-bao-tri.vi.md) | architecture | N |
| [06 Chất lượng, hao hụt, giá thành](architecture/nacoms-manufacturing/06-chat-luong-hao-hut-gia-thanh.vi.md) | architecture | N |
| [07 Sales, CEO và điều hành](architecture/nacoms-manufacturing/07-sales-ceo-dieu-hanh.vi.md) | architecture | N |
| [08 Tích hợp Commerce Order với Manufacturing](architecture/nacoms-manufacturing/08-commerce-manufacturing-order-integration.vi.md) | architecture | N |
| [Capability blueprint food manufacturing](manufacturing/2026-08-26-nacoms-enterprise-food-manufacturing-capability-blueprint.vi.md) | plan | N |
| [Lộ trình nâng cấp operator-mobile](manufacturing/operator-mobile-upgrade-roadmap.vi.md) | plan | N |

## 10. Runbook cảnh báo (`alert-runbook`)

Chưa có file `<AlertName>.md` trong micro. Xem mục 7 và cổng Identity mục 4.

## 11. Hồ sơ và bằng chứng (`record`)

Nội dung giữ như đã viết (chỉ thêm, không sửa); trạng thái **N** vì chưa có người duyệt.

| Hồ sơ | Nội dung | TT |
|---|---|---|
| [Audit bảo mật IdentityService](security/identity-service-audit.md) | 18 phát hiện; tiến độ trong kế hoạch hardening | N |
| [Trạng thái triển khai Identity Control Plane](integration/identity-control-plane-implementation-status.vi.md) | Bằng chứng theo phần | N |
| [Đánh giá tích hợp Identity với admin-app](integration/identity-service-admin-app-coverage-assessment.vi.md) | Ảnh chụp mức bao phủ | N |
| [Session trên VIP local (đã sửa)](operations/local-auth-session-troubleshooting.vi.md) | Sự cố cookie domain môi trường local | N |
| [Đánh giá production microservices enterprise (2026-08-31)](architecture/enterprise-microservices-production-assessment-2026-08-31.vi.md) | Đánh giá | N |
| [Audit pattern Identity, Manufacturing, Commerce, Content](architecture/service-patterns-audit-2026-08-31.vi.md) | Audit | N |
| [Audit chuẩn hoá service](architecture/service-standardization-audit.vi.md) | Audit | N |
| [Ma trận triển khai roadmap nâng cấp (2026-09-01)](architecture/system-design-upgrade-phase-status-2026-09-01.vi.md) | Trạng thái theo phase | N |
| [Audit type/text xuyên service (2026-08-14)](audits/2026-08-14-services-contract-text-audit.vi.md) | Audit | N |
| [Bằng chứng triển khai DevSecOps K3s (2026-08-10)](evidence/k3s/2026-08-10-devsecops-implementation.md) | Bằng chứng | N |
| [Checklist bằng chứng go-live K3s](evidence/k3s-go-live-checklist.vi.md) | Bằng chứng | N |
| [Đánh giá capacity 5 host production](operations/production-host-capacity-assessment.vi.md) | Ảnh chụp host | N |
| [Manufacturing platform: triển khai và validation](operations/manufacturing-platform-implementation-validation.vi.md) | Báo cáo | N |
| [Audit UI/UX operator-mobile](operations/operator-mobile-ui-ux-audit.vi.md) | Audit | N |
| [Review migration StandardizePhysicalIdentifiers](operations/migration-reviews/20260827081000_StandardizePhysicalIdentifiers.md) | Review migration | N |
| [Trạng thái bảo mật 3P](security/3p-security-status.md) | Trạng thái theo bằng chứng | N |
| [Review bảo mật BFF (phase 8.6)](security/bff-security-review.md) | Review | N |
| [Tóm tắt hardening bảo mật](security/hardening-summary.md) | Tóm tắt | N |
| [Checklist OWASP Top 10 (2021)](security/owasp-checklist.md) | Checklist | N |
| [Danh mục nhà cung cấp BAA](security/BAA-VENDOR-REGISTRY.md) | Danh mục | N |

## 12. Đã thay thế và lưu trữ

| Tài liệu | TT | Thay bằng / lý do |
|---|---|---|
| [ADR 012: JWT ký RSA bất đối xứng](adr/012-jwt-asymmetric-rsa-signing.md) | T | [ADR 013: OpenIddict](adr/013-openiddict-identity-service.md) (ADR 013 ghi "Supersedes ADR 012") |
| [Workload identity production trên Docker Compose](security/production-workload-identity-compose.md) | L | Production chạy trên K3s do OpenShip quản lý (xem cổng Identity mục 6) |
| [Migration mật khẩu admin Identity](operations/identity-admin-secret-migration.vi.md) | L | Quy trình một lần trước OpenShip (xem cổng Identity mục 6) |
| [Triển khai Manufacturing trên Docker Swarm](operations/manufacturing-swarm-deployment.vi.md) | L | Đúng bốn service của stack Swarm (Identity, Commerce, Content, Manufacturing) nay được OpenShip dựng trên K3s từ `openship.yaml` → `docker/docker-compose.openship.yml` (thay đổi tới 2026-11-18, workflow `openship-deploy.yml`); `docker/swarm/` không đổi từ 2026-09-04 |
| [Review authorization và shared foundation](research/2026-07-30-authorization-microservices-shared-foundation-review.md), [workload identity không credential tĩnh](research/2026-08-03-workload-identity-zero-static-secret-architecture.vi.md), [năng lực Authentik](research/2026-08-12-identity-service-authentik-enterprise-capability-assessment.vi.md), [fine-grained RBAC: chuẩn và blueprint](research/2026-08-13-fine-grained-rbac-standards-and-upgrade-blueprint.vi.md), [chuẩn hoá theo IAM bigtech](research/2026-08-14-bigtech-identity-control-plane-standardization.vi.md), [sẵn sàng production enterprise](research/2026-08-14-identity-service-enterprise-production-readiness.vi.md), [IAM control plane kiểu AWS](research/2026-08-15-aws-like-iam-control-plane-for-his-hope.vi.md) | L | Nghiên cứu Identity, không ràng buộc |
| [Dapr building blocks và reliability](research/2026-08-03-dapr-building-blocks-reliability-assessment.vi.md), [truy xuất và an toàn thực phẩm](research/2026-08-25-food-manufacturing-traceability-automation-research.vi.md), [gap analysis nền tảng agent](dev/agent-platform-gap-analysis.md) | L | Nghiên cứu, không ràng buộc |

## 13. Cây không quản trị

Khai báo trong `scripts/docs/check_docs.py` (`NON_GOVERNED`, kèm lý do); checker bỏ qua, không thêm front-matter.

| Thư mục | Lý do |
|---|---|
| [`knowledge/`](knowledge/INDEX.md) | Knowledge base cho agent: front-matter riêng (`id`, `type`, `domain`, `tags`, `severity`) do `knowledge/scripts/generate-index.ps1` đọc để sinh `INDEX.md`; `opencode.json` và `AGENTS.md` trỏ agent vào đây. Thêm trường chuẩn (`type`) sẽ đụng trường `type` của script |
| [`design-systems/`](design-systems/his-hope-open-design/DESIGN.md) | Gói Open Design (`manifest.json`, entry `DESIGN.md`, `tokens.css`) do công cụ thiết kế đọc |
| `design-references/` | Repo tham khảo bên thứ ba được clone nguyên vẹn (git lồng nhau), không phải tài liệu của chúng ta |
| [`ecc-imported-skills/`](ecc-imported-skills/README.md) | Skill agent nhập nguyên văn từ ECC; định dạng do upstream quản lý |
| `superpowers/` | Spec/plan theo đợt do công cụ phát triển sinh ra (Identity 2026-07-23 → 2026-11-01 và các đợt khác) |
| `openapi/` | `identity-v1.json` sinh từ API, không có Markdown |

## 14. Ghi chú rà soát (chưa kiểm lại với mã nguồn)

Trạng thái được giữ khi chưa chắc; owner cần rà soát và chuyển `approved`, `superseded` hoặc `archived`:

| Tài liệu | Điểm cần kiểm |
|---|---|
| Toàn bộ tài liệu **N** | Viết tháng 7–11 bởi một người/agent, chưa có người duyệt thứ hai. Đổi sang `approved` sau khi owner khác người viết duyệt; cập nhật `last_reviewed` khi rà soát nội dung |
| Cổng Identity (đổi trạng thái) | 38 tài liệu thuộc cổng Identity trước đây gắn `approved` không có bằng chứng duyệt độc lập nay là `draft`; giữ `approved` chỉ các ADR ghi `Accepted` (006, 010, 013 BFF, 013 OpenIddict, 015). Ghi chú riêng: cổng Identity mục 7 |
| [ADR 002: CockroachDB](adr/002-cockroachdb-global-multi-region.md), [CockroachDB lỗi](runbooks/crdb-failure.md), [tổng quan kiến trúc](architecture.md) | Workload do OpenShip dựng (`docker/docker-compose.openship.yml`) dùng PostgreSQL dùng chung; nhưng `appsettings.Production.json` của IdentityService và `cockroach/` vẫn còn tham chiếu CockroachDB. Quyết định ADR 002 còn hiệu lực hay cần ADR thay thế |
| [ADR 008: Cilium](adr/008-defense-in-depth-network-policies.md), [hướng dẫn triển khai production](operations/deployment-guide.md) | `cilium/` không đổi từ 2026-09-01; chưa đối chiếu với CNI/mesh của cụm OpenShip hiện tại |
| Nhóm K3s tự vận hành tháng 8: [orchestrator](operations/k3s-production-orchestrator.vi.md), [runbook K3s production](operations/k3s-production-deployment-runbook.vi.md), [triển khai K3s](operations/k3s-deployment.md), [load balancer ngoài](operations/k3s-external-load-balancer.vi.md), [Argo CD](runbooks/argocd-bootstrap.vi.md), [Harbor](runbooks/harbor-public-https.vi.md), [Vault PKI Harbor](runbooks/vault-pki-harbor.vi.md), [CSI](runbooks/shared-storage-csi-viettel.vi.md), [backup CNPG](operations/cnpg-azure-minio-backup-strategy.vi.md), [production gates](architecture/production-gates.md), [SPIRE HA](architecture/production-ha-spire-k3s.md), [lộ trình K3s enterprise](architecture/k3s-enterprise-production-upgrade.vi.md) | `ansible/`, `k8s/` và các workflow tương ứng không đổi từ 2026-09-04, trong khi production micro triển khai qua OpenShip (`openship.yaml`, `openship-deploy.yml`). Nếu cụm tự vận hành đã ngừng: chuyển `archived` |
| [Quy trình release](development/release-process.md) | Trỏ tới `.github/workflows/release.yml`, `cicd/argo/his-hope-production.yaml`, `cicd/tekton/release-pipeline.yaml` không tồn tại; workflow thực tế là `openship-deploy.yml`, `gitops-release-promotion.yml`, `shared-platform-release.yml` |
| Runbook sự cố cũ: [brute force](runbooks/brute-force.md), [token theft](runbooks/token-theft.md), [service unavailable](runbooks/service-unavailable.md), [OOM](runbooks/oom-kill.md), [độ trễ cao](runbooks/high-latency.md), [RabbitMQ](runbooks/rabbitmq-failure.md), [Redis](runbooks/redis-failure.md), [PHI](runbooks/phi-exfiltration.md), [deploy lỗi](runbooks/failed-deployment-rollback.md), [on-call](operations/on-call-guide.md), [monitoring](operations/monitoring-guide.md) | Lệnh dùng tên `deploy/his-hope-*` và namespace `his-hope`; workload production do OpenShip dựng trong namespace project. Kiểm lại lệnh trước khi duyệt |
| [Hướng dẫn phát triển](development/development-guide.md), [hướng dẫn tạo microservice](architecture/microservice-development-guide.vi.md) | Ví dụ dùng `NotificationService`/`OrderService` (không có trong `src/Services`); xác nhận là ví dụ minh hoạ |
| [Tổng quan kiến trúc](architecture.md) | Ghi ".NET 8 + Angular 17"; admin-app đang dùng Angular 21 |
| [Di chuyển K3s sang GKE](operations/k3s-to-gke-migration.md), [lộ trình enterprise](enterprise-roadmap.md) | Kế hoạch tháng 7 chưa có quyết định thực hiện; quyết định giữ (`draft`) hay `archived` |
