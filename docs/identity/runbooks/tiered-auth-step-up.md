---
title: Đăng nhập phân tầng, step-up và chính sách rủi ro
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: đăng nhập phân tầng, step-up và chính sách rủi ro

**Status:** production từ 2026-11-30 với `Security:ClientMaxAuthAge` (openship-warpgate, openship-vault,
openship-headplane: 60 phút + MFA), `Security:PrivilegedPasskey:Mode=Enforce`, `Security:RiskPolicy:Mode=Enforce`
(commit `5991e10a`, `42fdc974`, `bf349e7b`, `7536a462`). Kiến trúc: [mục 2](../architecture/identity-security-architecture.md#2-đăng-nhập-phân-tầng-và-step-up).

## Mục đích và phạm vi

Thêm/bớt client vào Tầng 2, đổi chế độ passkey đặc quyền hoặc chính sách rủi ro, và xử lý phản ánh của người dùng bị
403 `step_up_required`, `passkey_step_up_required`, `passkey_required`, `risk_policy_denied` hoặc bị hỏi đăng nhập lại.

## Điều kiện trước

- Người thực hiện có quyền commit `developer` của repo micro và quyền deploy IdentityService qua OpenShip.
- Kiểm tra không có deploy IdentityService khác đang chạy; báo trước cho người đang dùng console (Warpgate, Vault) vì
  deploy làm mới pod.
- Hạ chế độ (Enforce → Report/Warn) là thay đổi giảm bảo mật: cần người duyệt thứ hai (vai trò Bảo mật) và ghi vào nhật ký
  thay đổi production (`openship/docs/security/change-log.md`).

## Xử lý phản ánh (chỉ đọc trước)

1. Lấy mã lỗi từ người dùng (`errorCode` trong body 403, hoặc màn hình đăng nhập).
2. `step_up_required`: người dùng chưa có MFA trong 15 phút. Hướng dẫn đăng xuất, đăng nhập lại với MFA/passkey rồi thử
   lại trong 15 phút. Nếu vẫn lỗi trên `admin-write`/`break-glass`: phiên đang ở band `medium`; xem `IAM > Risk`
   (`/iam/risk`) hoặc `GET /api/v1/admin/iam/risk/events` cho người đó.
3. `passkey_step_up_required` hoặc `passkey_required`: tài khoản là super admin hoặc thành viên `openship-ops-*`. Đăng
   nhập bằng passkey. Nếu người đó chưa có passkey: đăng ký passkey trong trang tài khoản (TOTP chỉ là dự phòng khi chưa
   có passkey).
4. `risk_policy_denied`: band `high`. Đọc lý do (`reasons`) trên `/iam/risk`. Với break-glass, đăng nhập passkey mới
   (≤ 15 phút) gỡ deny. Với `admin-write`: nếu lý do là tín hiệu thật (refresh token tái dùng, khoá tài khoản, tín hiệu host)
   xử lý như sự cố theo [ứng phó sự cố bảo mật](../../operations/security-incident-response.md).
5. Warpgate/Vault/Headplane đòi đăng nhập lại sau 60 phút: đúng thiết kế. `access_denied` ngay sau đăng nhập: người dùng
   chưa đăng ký MFA (log IdentityService: `requires MFA but ... has no MFA enrolled`).

## Thay đổi cấu hình

1. Sửa `src/Services/IdentityService/IdentityService.Api/appsettings.Production.json`:
   - Thêm client Tầng 2: một mục `{ "ClientId": "<client>", "MaxAuthAgeMinutes": 60, "RequireMfa": true }` trong
     `Security:ClientMaxAuthAge`. `ClientId` phải khớp đúng (phân biệt hoa thường).
   - Đổi chế độ: `Security:RiskPolicy:Mode` (`Off|Report|Enforce`), `Security:PrivilegedPasskey:Mode` (`Off|Warn|Enforce`).
     Giá trị lạ của `RiskPolicy:Mode` làm IdentityService dừng khởi động ngoài Development/Testing.
2. Chạy test liên quan: `dotnet test tests/IdentityService/IdentityService.IntegrationTests --filter "FullyQualifiedName~ClientMaxAuthAge|FullyQualifiedName~StepUpAuthenticationGuard|FullyQualifiedName~AssurancePolicyMiddleware"`.
3. Commit lên `developer`, deploy IdentityService qua OpenShip (micro build HEAD của `developer`; xác nhận commit được build).
4. Ghi nhật ký thay đổi production.

Khẩn cấp (không chờ build): đặt biến môi trường của IdentityService trong project OpenShip, ví dụ
`Security__RiskPolicy__Mode=Report`, rồi redeploy. Ghi lại để gỡ khi bản sửa cấu hình đã deploy.

## Kiểm tra sau

- Tầng 2: mở client trong cửa sổ ẩn danh; sau đăng nhập, ID token có `auth_time` và `amr` chứa yếu tố thứ hai.
- Risk: `/iam/risk` hiện sự kiện `risk_policy_step_up_required`/`risk_policy_denied` (Enforce) hoặc
  `risk_policy_would_*` (Report).
- Passkey: scorecard `privileged_passkey_coverage` (`/iam/zero-trust`) không giảm.

## Rollback

Trả lại giá trị trước trong `appsettings.Production.json` (hoặc gỡ biến môi trường), deploy, ghi nhật ký. Giá trị an toàn
khi nghi ngờ chính sách gây khoá diện rộng: `Security:RiskPolicy:Mode=Report` (ghi lại nhưng không từ chối).

## Nhật ký thực hiện

| Ngày (UTC) | Thay đổi | Commit | Người làm / duyệt (vai trò) |
|---|---|---|---|
| 2026-11-30 | ClientMaxAuthAge Warpgate, Vault; break-glass MFA ≤ 15 phút | `5991e10a` | Identity |
| 2026-11-30 | Thêm openship-headplane | `42fdc974` | Identity |
| 2026-11-30 | RiskPolicy Report → Enforce | `7536a462` | Identity |
