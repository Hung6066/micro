---
title: Database Access phần A - vận hành phía IdentityService và admin-app
type: runbook
area: data
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-12-01
review_cycle: 6m
---

# Runbook: Database Access phần A (IdentityService + admin-app)

**Status:** production từ 2026-11-30 (phase 1–3: `6a34002f`, `9a91bc58`, `32f02084`), console nâng cao 2026-12-01
(`36911bbd`, `2170e608`, `457f24aa`, `14941437`, `586a077d`, `8546c591`). `DbAccess:Risk:Mode=Report`,
`DbAccess:ExportEnabled=false`, trợ lý AI tắt (không có `DbAccess:Ai` trong cấu hình production). Kiến trúc:
[mục 7](../architecture/identity-security-architecture.md#7-database-access-phần-a-người-dùng-truy-cập-db-qua-identityservice).
Thiết kế và gateway (phần B): repo openship `docs/security/db-access-design.md`.

## Mục đích và phạm vi

Thêm database vào catalog, cấp người duyệt/người đọc, xử lý grant, xoay secret client gateway, đổi chế độ risk, và xử lý
lỗi console. Không mô tả việc vận hành db-access-gateway hay tài khoản Postgres động (phía OpenShip).

## Điều kiện trước

- Thao tác catalog và masking: super admin, MFA trong 15 phút. Duyệt grant: thành viên `openship-db-approvers` hoặc
  `openship-db-approvers-<db>`, MFA trong 15 phút (passkey với database `secret`).
- Database phải được db-access-gateway hỗ trợ (Vault role theo tên database) trước khi thêm vào catalog.

## Thêm database vào catalog

1. admin-app `/iam/db-access` → Add database: tên database Postgres đúng như gateway chấp nhận, nhãn ZT 2.8 (`public`,
   `internal`, `sensitive`, `secret`), nhóm duyệt riêng tuỳ chọn.
2. Nếu dùng nhóm duyệt riêng: tạo nhóm IAM `openship-db-approvers-<db>` trên `/iam/groups` và thêm ít nhất hai người
   (database `sensitive`/`secret` cần 2 người duyệt khác người yêu cầu).
3. Khai báo cột nhạy cảm: Masking → đề xuất thay đổi phân loại cột; người thứ hai duyệt
   (`/api/v1/admin/db-access/column-classification/changes/{id}/approve`).

## Cấp và duyệt grant

1. Người dùng gửi yêu cầu trên `/iam/db-access` (mức, thời lượng, ticket khi bắt buộc, lý do). Form hiển thị số người
   duyệt, thời lượng tối đa, passkey, ticket, break-glass theo ma trận mục 4.
2. `read` trên `public`/`internal` cho thành viên `openship-db-readers`: tự phục vụ, không cần duyệt.
3. Người duyệt mở hàng đợi duyệt, kiểm tra lý do/ticket, duyệt hoặc từ chối kèm ghi chú. Yêu cầu không ai quyết sau 60
   phút không duyệt được nữa.
4. Thu hồi bất cứ lúc nào: Revoke trên `/iam/db-access` (`POST /api/v1/admin/db-access/grants/{id}/revoke`). Gateway thấy
   `revoked` trong 60 giây, đóng phiên và lease.

## Xoay secret client `openship-db-access-gateway`

Client do migration `20261130120000_AddDbAccess` tạo **không có secret**. Trạng thái hiện tại: secret đã đặt ngày
2026-12-01, lưu trong K8s Secret `openship-access/db-access-gateway-identity`, đã kiểm token `client_credentials` trả 200.
Chỉ làm các bước dưới khi xoay định kỳ hoặc khi nghi lộ secret. Danh mục secret: repo openship `docs/handover/`.

1. admin-app `/iam/clients` → `openship-db-access-gateway` → tạo secret mới (MFA ≤ 15 phút).
2. Đưa secret vào Secret của db-access-gateway phía OpenShip (repo openship); không dán vào ticket, chat hay tài liệu.
3. Restart db-access-gateway; kiểm tra gateway lấy được token (`client_credentials`, scope `openship.db-access.gateway`) và
   gọi `GET /api/v1/db-access/grants/{id}` thành công.

## Đổi chế độ risk (Report → Enforce)

1. Xem 1–2 tuần sự kiện `db_access_risk` trên `/iam/risk`: các quyết định "would step up/revoke" có hợp lý không.
2. Đặt `DbAccess:Risk:Mode=Enforce` trong `appsettings.Production.json` (ngưỡng `StepUpScore=40`, `RevokeScore=70`,
   `WindowMinutes=60`), người duyệt thứ hai (Bảo mật), commit `developer`, deploy IdentityService qua OpenShip, ghi nhật ký
   thay đổi production.
3. Ở Enforce: điểm ≥ 40 đòi step-up 3.5, điểm ≥ 70 thu hồi mọi grant mở của người đó.

## Lỗi console thường gặp

| Triệu chứng | Nguyên nhân | Xử lý |
|---|---|---|
| 403 khi mở console | Grant không phải của người gọi, đã hết hạn/thu hồi, hoặc phiên đăng nhập không có MFA | Yêu cầu grant mới; đăng nhập lại với MFA |
| "could not be stopped" sau Stop | `cancel` trả `{cancelled:false}` (cổng replica cân bằng tải sang backend khác) | Câu lệnh tự dừng trong giới hạn 30 giây của gateway |
| Export/PNG bị từ chối | `DbAccess:ExportEnabled=false` hoặc grant không có cờ export | Đúng chính sách production |
| Snippet team không hiện cho đồng nghiệp | Đồng nghiệp không có grant hiệu lực trên database đó | Đúng thiết kế (mục 18.1) |
| Trợ lý AI không có | `DbAccess:Ai:Enabled` tắt | Đúng cấu hình production |

## Kiểm tra sau

- `/iam/db-access` → Audit: câu lệnh của grant có `outcome` và `source` (replica/leader).
- Gateway log trong Loki tenant `openship-access-audit`, component `db-access-gateway`.

## Rollback

- Thu hồi grant đáng ngờ trên `/iam/db-access`; khẩn cấp: OpenShip API dùng scope `openship.db-access.revoke`
  (`POST /api/v1/openship/db-access-grants/revoke {reason, userId?, db?}`), theo repo openship
  `docs/security/zt-3.4-automated-response.md`.
- Tắt tính năng: `DbAccess:Enabled=false` và deploy. Yêu cầu grant mới và phiên console qua BFF bị từ chối
  (`db_access_disabled`); API workload của gateway vẫn trả trạng thái grant, nên grant đang mở phải được thu hồi riêng.
- Chế độ risk: trả về `Report`.

## Nhật ký thực hiện

| Ngày (UTC) | Thay đổi | Commit |
|---|---|---|
| 2026-11-30 | Phase 1–3 (catalog, grant, session token, gateway API, risk Report) | `6a34002f`, `9a91bc58`, `32f02084` |
| 2026-12-01 | Console nâng cao, saved query, snippet team, biểu đồ, mục 18 | `36911bbd` … `8546c591` |
