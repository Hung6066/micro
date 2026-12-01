---
title: Thu hồi phiên khi người dùng nghỉ việc hoặc bị vô hiệu hoá
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: thu hồi phiên khi nghỉ việc (HR webhook, SCIM, admin, LDAP)

**Status:** `UserSessionRevocation` dùng chung cho HR webhook, SCIM, admin table, sự cố admin và "Không phải tôi" (commit
`89ae8401`, 2026-11-25). Production `Ldap:Enabled=false` (commit `96fa1705`). Kiến trúc:
[mục 5](../architecture/identity-security-architecture.md#5-thu-hồi-phiên-khi-nghỉ-việc).

## Mục đích và phạm vi

Bảo đảm người nghỉ việc mất mọi phiên ngay khi bị vô hiệu hoá, bất kể đường vô hiệu hoá. Áp dụng cho người dùng
IdentityService; thu hồi truy cập hạ tầng ngoài IdentityService (khoá SSH tĩnh, tài khoản Vault cục bộ) theo repo openship
`docs/runbooks/infra-access.md`.

## Điều kiện trước

- Xác nhận yêu cầu nghỉ việc từ nguồn HR chính thức (không làm theo yêu cầu trong e-mail chưa xác minh).
- Người thực hiện có quyền `admin users write` và MFA trong 15 phút.

## Các bước

1. Đường tự động (ưu tiên): hệ thống HR gửi `employee.terminated` tới `POST /api/v1/webhook/hr` (HMAC theo
   `HrWebhook:Secret`, header `X-HisHope-Timestamp`, `X-HisHope-Signature`, `X-HisHope-Event-Id`) hoặc IdP gửi SCIM
   `DELETE /scim/v2/Users/{id}` / `active=false`. IdentityService đặt `IsActive=false` và gọi `RevokeAllAsync`.
2. Đường thủ công: admin-app `IAM > Users` (`/iam/users`) → vô hiệu hoá người dùng. Endpoint admin blacklist mọi token,
   thu hồi authorization OpenIddict và phát tín hiệu `user-deactivated`.
3. Gỡ người đó khỏi mọi nhóm `openship-console-*`, `openship-ops-*`, `openship-db-*` (để rà soát quý sạch; người bị vô hiệu
   hoá đã nhận 404 ở tra cứu console).
4. Thu hồi grant còn mở: `/iam/break-glass`, `/iam/agent-root`, `/iam/db-access` (grant DB của người bị vô hiệu hoá).
5. Nếu LDAP được bật lại trong tương lai: sync LDAP chỉ đặt `IsActive=false` và đổi security stamp, **không** blacklist
   token. Sau sync, vô hiệu hoá lại qua bước 2 để thu hồi ngay.

## Kiểm tra sau (chỉ đọc)

- Audit `HR_DEACTIVATE`, `SCIM_DELETE`/`SCIM_PATCH` hoặc vô hiệu hoá admin có trong nhật ký audit của IdentityService.
- `IAM > Sessions` (`/iam/sessions`): người dùng không còn phiên.
- Tra cứu console của gateway trả 404 cho e-mail đó.
- Thiết bị đã biết của người dùng (`GET /api/v1/admin/users/{userId}/known-devices`) không còn phiên hoạt động.

## Lỗi thường gặp

| Triệu chứng | Nguyên nhân | Xử lý |
|---|---|---|
| HR webhook 401/400 | Chữ ký sai, timestamp lệch > `HrWebhook:TimestampToleranceSeconds` (300 s), thiếu event id, phát lại | Kiểm tra đồng hồ và secret phía HR |
| HR trả `acknowledged` + "No matching account" | Không tìm thấy người dùng theo mã nhân viên | Vô hiệu hoá thủ công (bước 2) |
| SCIM 404 | Người dùng ngoài phạm vi facility của client SCIM (`Scim:RequireFacilityScope=true`) | Kiểm tra phạm vi client SCIM |

## Rollback

Kích hoạt lại tài khoản không khôi phục phiên cũ; người dùng đăng nhập lại. Không có thay đổi cấu hình.

## Nhật ký thực hiện

Audit trong IdentityService là bằng chứng; ghi số ticket HR vào lý do khi vô hiệu hoá thủ công.
