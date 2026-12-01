---
title: Cấp và thu hồi truy cập console OpenShip qua nhóm IAM và break-glass
type: runbook
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: truy cập console OpenShip qua nhóm IAM và break-glass bốn mắt

**Status:** production từ 2026-11-21 (commit `5b09fcf3`), nhóm ops và break-glass hạ tầng từ 2026-11-24 (`18c99766`),
break-glass MFA ≤ 15 phút từ 2026-11-30 (`5991e10a`). Kiến trúc: [mục 3–4](../architecture/identity-security-architecture.md#3-truy-cập-console-openship-qua-nhóm-iam).
Phía gateway/Warpgate: repo openship `docs/runbooks/infra-access.md`, `docs/runbooks/secure-service-access.md`.

## Mục đích và phạm vi

Cho một người quyền đọc/ghi console (Headscale, Grafana, Vault, Headplane, Platform, Warpgate, kubectl) hoặc quyền root
node/cluster có hạn, và thu hồi. Không dùng cho truy cập database (xem [Database Access](db-access-operations.md)).

## Điều kiện trước

- Người cấp có quyền IAM (`/iam/groups`) và MFA trong 15 phút (thao tác ghi IAM dùng bộ lọc step-up).
- Người nhận đang hoạt động, e-mail duy nhất, đã đăng ký MFA (Warpgate/Vault/Headplane đòi MFA ≤ 60 phút), và nếu thuộc
  `openship-ops-*` thì đã có passkey (passkey Enforce).
- Nhóm IAM có khoá bắt đầu bằng `openship-console-` hoặc `openship-ops-` đã tồn tại và đang hoạt động.

## Cấp vai trò console (thường trực)

1. admin-app → `IAM > Groups` (`/iam/groups`) → chọn nhóm `openship-console-...` hoặc `openship-ops-...` → thêm thành viên
   (API: `POST /api/v1/admin/iam/groups/{id}/members/{userId}`).
2. Ghi lý do cấp vào yêu cầu truy cập/ticket nội bộ; rà soát quý (ZT 3.6) sẽ liệt kê thành viên.

## Cấp quyền ghi console hoặc root có hạn (break-glass bốn mắt)

1. Người yêu cầu (MFA ≤ 15 phút): `IAM > Break-glass` (`/iam/break-glass`) → tạo yêu cầu với người hưởng quyền,
   facility, permission `openship.console.write` (ghi console), `openship.node.root` (nhóm
   `openship-breakglass-node-admin`) hoặc `openship.cluster.admin` (nhóm `openship-breakglass-cluster-admin`), lý do ≥ 10 ký
   tự, thời lượng 1–30 phút. API: `POST /api/v1/admin/break-glass/requests`.
2. Người duyệt **khác** người yêu cầu và người hưởng quyền (MFA ≤ 15 phút, passkey nếu là tài khoản đặc quyền) duyệt
   trước khi hết hạn: `POST /api/v1/admin/break-glass/requests/{id}/approve`. Tự duyệt trả 403 `break_glass_self_approval`.
3. Hạn tính từ lúc tạo yêu cầu: duyệt muộn làm cửa sổ hiệu lực ngắn hơn.
4. Người hưởng quyền đăng nhập lại client (token mới mang nhóm/`writeUntil`); token mang nhóm break-glass không sống quá hạn
   grant.

## Thu hồi

- Vai trò thường trực: gỡ thành viên khỏi nhóm (`DELETE /api/v1/admin/iam/groups/{id}/members/{userId}`). IdentityService
  thu hồi authorization OpenIddict của người đó ngay, nên refresh không giữ được vai trò cũ; lần tra cứu gateway kế tiếp
  không còn nhóm.
- Break-glass: `POST /api/v1/admin/break-glass/requests/{id}/revoke` trên `/iam/break-glass`.
- Nghỉ việc: [thu hồi phiên khi nghỉ việc](leaver-session-revocation.md).

## Kiểm tra sau (chỉ đọc)

- admin-app `/iam/break-glass`: yêu cầu ở trạng thái `approved`, `ExpiresAt` đúng.
- Tra cứu từ phía gateway (client `openship-console-gateway`, token `client_credentials` scope `openship.console.access`):
  `GET https://<identity-host>/api/v1/openship/console-access?email=<email>` trả `groups` gồm nhóm mong đợi và `writeUntil`
  khi có quyền ghi. Không dán token vào ticket hay chat.
- 404: người dùng không tồn tại, trùng e-mail hoặc bị vô hiệu hoá. `groups` rỗng kèm `deniedReason`: device posture
  Enforce (production hiện `Warn`).
- `/iam/infra-audit`: phiên Warpgate đang mở; `/iam/zero-trust`: `live_break_glass` phản ánh grant đang hiệu lực.

## Rollback

Thu hồi grant hoặc gỡ thành viên như trên. Không có thay đổi cấu hình trong runbook này.

## Nhật ký thực hiện

Mỗi break-glass đã có audit `BREAK_GLASS_REQUEST` và bản ghi thay đổi phân quyền trong IdentityService; ghi thêm vào nhật
ký thay đổi production khi break-glass dùng cho thay đổi hạ tầng.
