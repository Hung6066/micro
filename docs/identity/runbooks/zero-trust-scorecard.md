---
title: Scorecard Zero Trust của IdentityService (metric và scrape)
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: scorecard Zero Trust (ZT 3.7) và scrape `/metrics`

**Status:** gauge scorecard từ 2026-11-29 (commit `bf349e7b`); scrape qua địa chỉ pod từ 2026-11-30 (commit `2f2a6a66`,
`HostFiltering:AllowPodAddresses=true`). Kiến trúc: [mục 8](../architecture/identity-security-architecture.md#8-scorecard-zero-trust-zt-37).
Cảnh báo và dashboard ở repo openship: `docs/runbooks/IdentityZeroTrustScorecardRed.md`,
`docs/runbooks/IdentityZeroTrustScorecardStale.md`, Grafana "14 · Zero Trust scorecard".

## Mục đích và phạm vi

Khôi phục khi series `identity_zero_trust_*` mất hoặc cũ, và đọc scorecard để sửa chỉ số đỏ. Runbook cảnh báo phía openship
là điểm vào khi cảnh báo kêu; runbook này mô tả phía IdentityService.

## Điều kiện trước

Quyền xem Grafana/Prometheus, quyền super admin trên admin-app (trang `/iam/zero-trust`), quyền đọc kubectl namespace
`os-93c33576-micro-production` qua tailnet.

## Chẩn đoán (chỉ đọc)

1. `up{job="openship-micro-identityservice"}`: 0 hoặc trống nghĩa là scrape hỏng (container `micro-identityservice`,
   cổng 5003, `/metrics`).
2. Scrape trả 400: host filtering từ chối Host là IP pod. Kiểm tra `HostFiltering:AllowPodAddresses=true` có trong
   `appsettings.Production.json` của image đang chạy (loopback không bao giờ được thêm; tên host công khai giữ nguyên).
3. `time() - identity_zero_trust_scorecard_timestamp_seconds > 1800`: làm mới lỗi; lần lỗi giữ giá trị cũ. Xem log
   IdentityService quanh `ZeroTrustScorecard` (thường là lỗi truy vấn DB hoặc Loki relay cho `audit_chain_integrity`).
4. Không có series nào dù `up == 1`: `ZeroTrust:Scorecard:MetricsEnabled=false` hoặc meter `His.Hope.Identity` bị loại khỏi
   allow-list OpenTelemetry.
5. Giá trị: `identity_zero_trust_metric_status{key=...}` (0 green, 1 amber, 2 red) so với `identity_zero_trust_metric_target`.

## Xử lý chỉ số đỏ

| `key` | Hành động |
|---|---|
| `privileged_passkey_coverage`, `privileged_passkey_redundancy` | Người dùng đặc quyền đăng ký (thêm) passkey |
| `mfa_coverage` | Người dùng hoạt động thiếu yếu tố thứ hai đăng ký MFA, hoặc vô hiệu hoá tài khoản không dùng |
| `privileged_device_coverage`, `device_posture_pass_rate`, `silent_operator_devices` | Đăng ký thiết bị operator, gửi báo cáo posture (`/iam/zero-trust/devices`) |
| `stale_agent_devices`, `live_agent_root_grants` | Vô hiệu hoá thiết bị agent root không dùng; thu hồi grant không cần (`/iam/agent-root`) |
| `live_break_glass` | Thu hồi break-glass không còn cần (`/iam/break-glass`) |
| `overdue_access_reviews`, `quarterly_review_coverage` | Hoàn tất rà soát quý (`/iam/zero-trust/access-review`) |
| `audit_chain_integrity` | Xử lý như sự cố bảo mật: [ứng phó sự cố](../../operations/security-incident-response.md) |

## Rollback

Không có thay đổi trạng thái trong runbook này. Nếu cần tắt gauge tạm thời: `ZeroTrust:Scorecard:MetricsEnabled=false`
và deploy (cảnh báo Stale sẽ kêu; silence có chủ và hạn kết thúc).

## Nhật ký thực hiện

| Ngày (UTC) | Thay đổi | Commit |
|---|---|---|
| 2026-11-29 | Gauge scorecard trên Prometheus | `bf349e7b` |
| 2026-11-30 | `HostFiltering:AllowPodAddresses` | `2f2a6a66` |
