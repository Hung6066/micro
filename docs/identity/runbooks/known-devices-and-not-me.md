---
title: Thiết bị đã biết, đăng nhập lạ và "Không phải tôi"
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: thiết bị đã biết, number matching và "Không phải tôi"

**Status:** production từ 2026-11-30 (commit `36308e8a`, `436e0866`, `96fa1705`), `Security:UnfamiliarDevice:Mode=Warn`
(mặc định, không đặt trong cấu hình production). Kiến trúc:
[mục 9](../architecture/identity-security-architecture.md#9-thiết-bị-đã-biết-đăng-nhập-lạ-number-matching-không-phải-tôi).

## Mục đích và phạm vi

Hỗ trợ người dùng báo "không phải tôi", thiết bị không hiện trong danh sách, prompt "Có phải bạn không?" thất bại; và đổi
chế độ thiết bị lạ.

## Điều kiện trước

Người hỗ trợ có quyền `admin users read` (xem thiết bị) và `admin users write` + MFA ≤ 15 phút (thao tác trên tài khoản).
Xác minh danh tính người báo qua kênh đã biết trước khi thao tác thay họ.

## Người dùng báo "Không phải tôi"

1. Người dùng bấm liên kết trong e-mail "đăng nhập mới" (`/Account/NotMe`, dùng một lần, có hạn) và xác nhận. IdentityService
   kết thúc mọi phiên, chặn thiết bị, buộc đặt lại mật khẩu và gửi e-mail đặt lại.
2. Liên kết hết hạn/đã dùng: admin xem `GET /api/v1/admin/users/{userId}/known-devices`; vô hiệu hoá tạm người dùng hoặc
   dùng sự cố admin để thu hồi mọi phiên; yêu cầu đặt lại mật khẩu.
3. Coi là sự cố bảo mật nếu có dấu hiệu chiếm tài khoản: [ứng phó sự cố](../../operations/security-incident-response.md);
   xem `/iam/risk` cho người dùng đó.

## Thiết bị không có trong danh sách

Phiên bắt đầu trước khi registry được bật (2026-11-30) không được liệt kê. Người dùng đăng xuất và đăng nhập lại trên thiết
bị đó; thiết bị xuất hiện ở `/Account/Devices` hoặc admin-app `/account/devices`.

## Prompt "Có phải bạn không?" (number matching)

- Prompt sống 2 phút; chọn đúng số trong 3 lựa chọn trên thiết bị tin cậy. 3 lần từ chối thì chặn.
- Không đề xuất cho super admin và `openship-ops-*` khi passkey Enforce: những tài khoản này dùng passkey.
- 409 `sign_in_prompt_mismatch`: chọn sai số. 409 `sign_in_prompt_closed`: prompt đã được quyết định hoặc đóng.
- 403 `trusted_device_required`: thiết bị duyệt không phải thiết bị tin cậy của người dùng, hoặc chính là thiết bị đang
  đăng nhập (một thiết bị không tự duyệt cho mình); dùng passkey hoặc TOTP.
- Push "sign_in_prompt" cần app di động đã đăng ký push; e-mail đi qua [outbox](identity-email-delivery.md).

## Đổi chế độ thiết bị lạ

`Security:UnfamiliarDevice:Mode` = `Off | Warn | Enforce`. Sang `Enforce` (chỉ thiết bị tin cậy trong registry được coi là
quen) cần người duyệt Bảo mật, đổi trong `appsettings.Production.json`, deploy, ghi nhật ký thay đổi. Rollback: `Warn`.

## Kiểm tra sau

- `/Account/Devices`: thiết bị bị chặn hiển thị trạng thái đã chặn/đăng xuất.
- `IAM > Sessions` (`/iam/sessions`): không còn phiên cũ của người dùng.

## Nhật ký thực hiện

| Ngày (UTC) | Thay đổi | Commit |
|---|---|---|
| 2026-11-30 | Registry thiết bị, number matching, "Không phải tôi", trang thiết bị | `36308e8a`, `436e0866` |
