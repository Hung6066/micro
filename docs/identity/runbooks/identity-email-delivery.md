---
title: E-mail bảo mật của IdentityService (outbox + Cloudflare Email Sending)
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: e-mail bảo mật của IdentityService

**Status:** outbox và provider Cloudflare Email Sending từ 2026-11-30 (commit `36308e8a`). Production:
`ExternalProviders:Email:Provider=cloudflare`, `Enabled=true`. Kiến trúc:
[mục 10](../architecture/identity-security-architecture.md#10-hộp-thư-e-mail-và-cloudflare-email-sending).

## Mục đích và phạm vi

E-mail "đăng nhập mới", "Không phải tôi", đặt lại mật khẩu sau "Không phải tôi" và các e-mail khôi phục tài khoản đi qua
outbox Redis `hishop:identity:email-outbox` rồi tới Cloudflare. Runbook này xử lý khi e-mail không đến và khi xoay API key.

## Điều kiện trước

- Quyền ghi Vault tại `secret/data/his-hope/identity/client-secrets/email/cloudflare` (key `api_key`). Không in giá trị
  key ra terminal, log, ticket hoặc chat.
- Quyền xem Grafana/Prometheus của cụm production.

## Chẩn đoán (chỉ đọc)

1. Metric (job `openship-micro-identityservice`):
   - `identity_email_provider_delivers == 0`: provider `noop` hoặc tắt; e-mail không được gửi.
   - `identity_email_provider_ready == 0`: provider đã cấu hình nhưng không gửi được (thường thiếu/sai token Vault). Thư nằm
     ở đầu hàng, không mất, không tăng số lần thử.
   - `identity_email_outbox_depth` tăng liên tục: worker không gửi kịp hoặc bị chặn.
   - `rate(identity_email_outbox_dropped_total[1h]) > 0` với `reason="outbox_full"`: vượt 5 000 thư, thư cũ nhất bị bỏ.
   - `identity_email_sent_total` không tăng trong khi có đăng nhập mới.
2. Health `identity-email` (endpoint `/health`, tag `email`): `Degraded` ở Production khi provider không gửi được. Check
   này không thuộc `ready`, nên pod vẫn nhận traffic.
3. Log IdentityService: lỗi của `IdentityEmailOutboxWorker` (HTTP status từ Cloudflare).

## Xử lý

| Nguyên nhân | Bước |
|---|---|
| Thiếu/sai API key | Ghi key mới vào `secret/data/his-hope/identity/client-secrets/email/cloudflare` (`api_key`) bằng tài khoản quản trị Vault; chờ IdentityService đọc lại hoặc restart pod; xác nhận `identity_email_provider_ready == 1` |
| Cloudflare từ chối địa chỉ gửi | Kiểm tra `ExternalProviders:Email:From` thuộc miền đã bật Email Sending trong tài khoản Cloudflare `ExternalProviders:Email:AccountId` |
| Outbox đầy | Sửa nguyên nhân gửi trước; thư bị bỏ không khôi phục được, người dùng cần thao tác lại (ví dụ đặt lại mật khẩu) |
| Provider `noop` | Kiểm tra cấu hình hoặc biến môi trường `ExternalProviders__Email__*` ghi đè; thư vẫn nằm trong outbox và được gửi khi bật provider |
| Một người không nhận được thư | Từ chối vĩnh viễn (địa chỉ sai, bounce, suppression) bỏ thư ngay; lỗi tạm thời (429, 5xx) thử lại với độ trễ tăng dần rồi bỏ sau số lần tối đa | Kiểm tra địa chỉ e-mail của người dùng và danh sách suppression trong Cloudflare |

## Xoay API key

1. Tạo token mới trong Cloudflare (quyền Email Sending của đúng tài khoản), ghi vào Vault đường dẫn trên.
2. Restart IdentityService (deploy lại qua OpenShip hoặc xoá pod theo quy trình OpenShip), kiểm tra
   `identity_email_provider_ready == 1` và `identity_email_sent_total` tăng sau một e-mail thử (đăng nhập từ trình duyệt mới
   với tài khoản thử).
3. Thu hồi token cũ trong Cloudflare. Ghi nhật ký thay đổi production (không ghi giá trị).

## Rollback

Ghi lại token trước (nếu chưa thu hồi) vào Vault và restart. Tắt gửi tạm: `ExternalProviders:Email:Enabled=false` (thư vẫn
vào outbox, health báo Degraded).

## Nhật ký thực hiện

| Ngày (UTC) | Thay đổi | Commit |
|---|---|---|
| 2026-11-30 | Outbox + provider Cloudflare, health check `identity-email` | `36308e8a` |
