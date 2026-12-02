---
title: Chuyển dữ liệu một khách hàng từ DB shared sang DB dedicated
type: runbook
area: data
owner: Dữ liệu và database His.Hope
status: draft
classification: internal
last_reviewed: 2026-12-02
review_cycle: 6m
---

# Chuyển dữ liệu một khách hàng từ DB shared sang DB dedicated

**Status:** nháp 2026-12-02, chưa thực hiện trên production. Bước xuất/nhập theo tenant chưa có script trong repo
([ADR 018](../adr/018-tenant-placement-tier.md) Phase 3 ghi rõ phần này làm bằng công cụ DBA đã duyệt); khi viết script,
lưu dưới `scripts/tenant-placement/` và cập nhật runbook này.

## 1. Mục đích và phạm vi

Chuyển toàn bộ dữ liệu của **một** customer tenant (ví dụ `customer-example`) của một service (thường
`manufacturing`; làm lại cho `commerce`, `content` nếu cũng chuyển) từ DB shared sang DB dedicated, rồi đổi placement
để service đọc/ghi DB mới, sau đó xoá dữ liệu của tenant đó khỏi DB shared có bằng chứng.

Dùng khi khách đang chạy ở tier shared phải lên dedicated (hợp đồng mới, data residency, tải lớn). Khách dedicated ngay
từ đầu thì không cần runbook này ([onboard khách hàng](../operations/customer-tenant-onboarding.vi.md) mục 7).

Không thay đổi: identity của khách (tenant scope, client, user, membership nằm trong DB IdentityService là bảng global),
`tenant_id` trong token, API. Chỉ đổi nơi lưu dữ liệu nghiệp vụ.

## 2. Điều kiện trước (gates)

- [ ] Quyết định chuyển tier đã duyệt (Dữ liệu và database + Bảo mật), có ticket; ticket ghi vào `reason` của placement.
- [ ] DB dedicated đã tạo và migration áp **cùng phiên bản** với DB shared (`Provision-TenantPlacementDatabases.ps1`,
      [onboard tenant tier dedicated](tenant-placement-dedicated-tier.md) Phase C). Kiểm: bảng `__EFMigrationsHistory` hai
      DB có cùng migration cuối.
- [ ] DB dedicated có RLS: migration `EnableTenantRls` đã chạy, `relrowsecurity` và `relforcerowsecurity` bật trên mọi
      bảng có `tenant_key` (truy vấn ở mục 7).
- [ ] Tài khoản: role dịch vụ cho DB dedicated qua Vault (ZT 2.7, repo openship); role `<db>_cross_tenant` (chỉ đọc,
      Vault `database/roles/<db>-cross-tenant`) có trên DB shared (`db_access_provision.py verify` PASS).
- [ ] Connection string của DB dedicated đã nằm trong Vault/Secret của service, placement entry đã có với `active: false`.
- [ ] Backup DB shared mới nhất thành công và còn trong hạn giữ; backup đầu tiên của DB dedicated (rỗng) đã chạy.
- [ ] Khách đã được báo cửa sổ bảo trì theo hợp đồng; nhật ký thay đổi production (repo openship) có dòng kế hoạch.
- [ ] Không deploy service liên quan trong cửa sổ (migration phải đứng yên giữa lúc xuất và lúc nhập).

Quy tắc an toàn trong cả runbook:

- Không in connection string, mật khẩu, token. Phiên `psql` lấy credential từ lease Vault qua biến môi trường của chính
  tiến trình, không ghi vào file lệnh hay log.
- File xuất chứa dữ liệu khách (có thể là dữ liệu cá nhân nhạy cảm): chỉ lưu trên volume mã hoá của máy vận hành được
  chỉ định, quyền `0600`, mã hoá (`age`) nếu phải chuyển giữa máy, xoá khi kết thúc (mục 10).

## 3. Liệt kê bảng

Trên DB shared, liệt kê bảng có `tenant_key` và thứ tự khoá ngoại (cha trước con). Bảng con đã có `tenant_key` từ ADR 019
P0 (migration `AddTenantKeyToChildTables`), nên mọi bảng thuộc tenant lọc được trực tiếp, không cần join về bảng cha.

```sql
-- Bảng thuộc tenant
SELECT c.relname
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_key' AND NOT a.attisdropped
WHERE c.relkind IN ('r', 'p') AND n.nspname = 'public'
ORDER BY 1;

-- Độ sâu khoá ngoại: nhập theo depth tăng dần, xoá theo depth giảm dần
WITH RECURSIVE fk AS (
  SELECT conrelid AS child, confrelid AS parent
  FROM pg_constraint WHERE contype = 'f' AND conrelid <> confrelid
), lvl AS (
  SELECT c.oid AS tbl, 0 AS depth
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
  WHERE c.relkind IN ('r', 'p') AND n.nspname = 'public'
  UNION ALL
  SELECT fk.child, lvl.depth + 1 FROM fk JOIN lvl ON fk.parent = lvl.tbl WHERE lvl.depth < 50
)
SELECT tbl::regclass AS table_name, max(depth) AS depth FROM lvl GROUP BY tbl ORDER BY depth, 1;
```

Phân loại kết quả vào bảng kê của hồ sơ:

| Nhóm | Xử lý |
|---|---|
| Bảng có `tenant_key` | Xuất/nhập theo `tenant_key`, đối chiếu số dòng và hash (mục 7) |
| Bảng global dữ liệu tham chiếu (Manufacturing: `uoms`, `uom_conversions`) | Đảm bảo DB dedicated có cùng nội dung (seed của migration hoặc sao chép toàn bảng); không xoá ở shared |
| Bảng global kỹ thuật (`outbox_messages`, `event_receipts`, `__EFMigrationsHistory`) | Không chuyển; outbox phải được xả hết trước khi xuất (mục 4) |
| `saga_instances` (global có ghi chú tồn đọng trong `scripts/ci/tenant-rls-global-tables.json`) | Kiểm không còn saga đang chạy của tenant (`tenant_key = 'customer-example'` và trạng thái chưa kết thúc) trước khi xuất; nếu còn thì đợi hoặc huỷ theo nghiệp vụ |
| Bảng có khoá ngoại tự tham chiếu | Nhập theo thứ tự id cha trước (hoặc hai bước: nhập với cột tham chiếu NULL rồi cập nhật) |

## 4. Đóng băng (freeze window)

Chưa có chế độ "chỉ đọc theo tenant" trong service. Cách đóng băng hiện tại:

1. Thông báo khách bắt đầu cửa sổ.
2. Deactivate scope tenant (`POST /api/v1/admin/iam/scopes/{id}/deactivate`, tài khoản HQ) để không phát token mới;
   thu hồi phiên/refresh token của user trong tenant; chờ access token hiện có hết hạn (TTL access token của
   IdentityService).
3. Thu hồi mọi support elevation đang mở cho tenant.
4. Xác nhận không còn ghi: trong Loki/trace, không còn request ghi (`POST/PUT/PATCH/DELETE`) có tenant
   `customer-example` trong 10 phút; trên DB shared, giá trị `max(updated_at)` (hoặc cột thời gian tương đương) của các
   bảng lớn không đổi giữa hai lần đo cách nhau 5 phút.
5. Xả hàng đợi: outbox của service không còn dòng chưa gửi; queue RabbitMQ của consumer liên quan về 0 message
   (message cho tenant đến sau thời điểm này sẽ đi theo placement hiện hành, tức là vẫn vào DB shared, nên phải xả trước).
6. Ghi thời điểm bắt đầu freeze (UTC) vào hồ sơ.

## 5. Xuất theo `tenant_key`

Phiên đọc trên DB shared bằng role `<db>_cross_tenant` (lease Vault chỉ đọc, 1 h; policy `tenant_cross_read` cho
phép đọc mọi tenant, vì vậy **luôn** lọc `WHERE tenant_key = ...`). Một transaction `REPEATABLE READ` cho mọi bảng để
có ảnh chụp nhất quán:

```sql
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
\copy (SELECT * FROM manufacturing_lots WHERE tenant_key = 'customer-example' ORDER BY id) TO 'out/manufacturing_lots.csv' WITH (FORMAT csv, HEADER true)
-- lặp cho từng bảng ở mục 3, cùng transaction
COMMIT;
```

Sau khi xuất:

- Ghi số dòng từng bảng (`wc -l` trừ header, hoặc `SELECT count(*) ... WHERE tenant_key = ...` trong cùng transaction).
- Tính hash nội dung từng bảng ngay trên DB (dùng lại ở mục 7):

  ```sql
  SELECT md5(string_agg(t::text, E'\n' ORDER BY t.id)) FROM manufacturing_lots t WHERE t.tenant_key = 'customer-example';
  ```

- `sha256sum out/*.csv > out/SHA256SUMS`; lưu `SHA256SUMS` và bảng đếm vào hồ sơ (không lưu dữ liệu vào hồ sơ).

## 6. Nhập vào DB dedicated

Phiên ghi trên DB dedicated bằng role dịch vụ (lease Vault) hoặc owner của DB. Đặt tenant cho phiên để `WITH CHECK`
của policy `tenant_isolation` cho phép ghi; dòng có `tenant_key` khác sẽ bị từ chối, đó là kiểm tra thêm:

```sql
SELECT set_config('app.tenant_key', 'customer-example', false);
BEGIN;
\copy manufacturing_lots FROM 'out/manufacturing_lots.csv' WITH (FORMAT csv, HEADER true)
-- lặp theo depth tăng dần ở mục 3
COMMIT;
```

- Một transaction cho toàn bộ; lỗi ở bất kỳ bảng nào thì `ROLLBACK`, sửa, chạy lại từ đầu (DB dedicated vẫn rỗng).
- Sequence/identity (nếu bảng dùng): `SELECT setval(pg_get_serial_sequence('<bảng>', '<cột>'), max(<cột>)) FROM <bảng>;`.
  Bảng dùng `uuid` không cần.
- `ANALYZE;` sau khi nhập.

## 7. Kiểm tra trước khi đổi placement

Ghi kết quả từng dòng vào hồ sơ:

| # | Kiểm tra | Cách | Đạt khi |
|---|---|---|---|
| V1 | Số dòng từng bảng | `count(*)` ở shared (`WHERE tenant_key=...`, role cross-tenant) và ở dedicated (phiên đặt `app.tenant_key`) | Bằng nhau mọi bảng |
| V2 | Nội dung | Truy vấn `md5(string_agg(...))` mục 5 chạy ở cả hai DB | Trùng mọi bảng |
| V3 | Không có tenant lạ ở dedicated | Phiên owner đặt `app.tenant_key` = tenant khác: mọi bảng `count(*) = 0`; và `SELECT DISTINCT tenant_key` qua role cross-tenant của DB dedicated (nếu đã tạo) chỉ có `customer-example` | Đúng |
| V4 | RLS bật và ép buộc | `SELECT relname, relrowsecurity, relforcerowsecurity FROM pg_class WHERE relname IN (<bảng mục 3>);` và `SELECT tablename FROM pg_policies WHERE policyname = 'tenant_isolation';` | Mọi bảng `true/true`, có policy |
| V5 | Fail closed | Phiên không đặt `app.tenant_key`: `SELECT count(*)` mọi bảng | 0 |
| V6 | Ghi sai tenant bị chặn | Phiên đặt `app.tenant_key='customer-example'`, thử `INSERT` một dòng `tenant_key='other'` trong transaction rồi `ROLLBACK` | Lỗi vi phạm policy |
| V7 | Dữ liệu tham chiếu | So `uoms`, `uom_conversions` giữa hai DB | Trùng |

Không đạt bất kỳ dòng nào: không đổi placement; xem mục 9 (rollback trước khi chuyển).

## 8. Đổi placement

1. Trong `config/conglomerate/tenant-placement.v1.json`, entry của tenant: `active: true` (global `enabled: true`).
   Service có `TenantPlacement:Enabled=true`. Commit cấu hình, triển khai theo quy trình release, ghi nhật ký thay đổi.
2. Khởi động lại service; `/health/ready` xanh. Production dừng khởi động nếu thiếu connection string.
3. Smoke test với tài khoản thử của khách (hoặc người của khách trong cửa sổ): đọc vài bản ghi đã biết, tạo một bản
   ghi thử rồi xoá. Kiểm bản ghi mới nằm ở DB dedicated và **không** xuất hiện ở DB shared
   (`count(*) WHERE tenant_key='customer-example'` ở shared không tăng).
4. Kiểm tenant shared khác vẫn bình thường (một tenant thử).
5. Activate lại scope tenant, báo khách hết cửa sổ. Ghi thời điểm kết thúc freeze.

## 9. Rollback

| Thời điểm | Cách làm | Mất dữ liệu |
|---|---|---|
| Trước mục 8 | Không đổi gì ở shared; `TRUNCATE` hoặc tạo lại DB dedicated; activate lại scope | Không |
| Sau mục 8, trước khi activate scope | Đặt lại `active: false`, khởi động lại service; dữ liệu shared còn nguyên từ lúc freeze | Không (chỉ bản ghi smoke test ở dedicated) |
| Sau khi khách đã ghi vào dedicated | Freeze lại (mục 4), xuất phần dữ liệu mới từ dedicated theo cách mục 5, nhập lại vào shared (phiên đặt `app.tenant_key`), đối chiếu, rồi `active: false` | Không nếu làm đủ; quyết định bởi Dữ liệu và database + Bảo mật |
| Sau mục 10 (đã xoá ở shared) | Khôi phục từ dedicated như dòng trên, hoặc từ backup shared (PITR) vào DB tạm rồi xuất theo `tenant_key` | Theo RPO |

Vì vậy dữ liệu ở shared **giữ nguyên** trong thời gian theo dõi (mặc định 14 ngày, hoặc theo hợp đồng) trước khi dọn.

## 10. Dọn dữ liệu của tenant ở DB shared

Chỉ làm sau thời gian theo dõi, khi Dữ liệu và database và Bảo mật duyệt (người duyệt khác người thực hiện), và Pháp chế
không có yêu cầu giữ (legal hold).

1. Đếm lại từng bảng ở shared (`WHERE tenant_key = 'customer-example'`); lưu bảng đếm "trước".
2. Xoá trong một transaction, phiên role dịch vụ của DB shared với `app.tenant_key` đặt đúng tenant. RLS giới hạn lệnh
   xoá vào đúng tenant đó; `WHERE` tường minh là lớp thứ hai:

   ```sql
   SELECT set_config('app.tenant_key', 'customer-example', false);
   BEGIN;
   DELETE FROM <bảng sâu nhất> WHERE tenant_key = 'customer-example';
   -- lặp theo depth giảm dần ở mục 3; ghi rows_affected từng lệnh
   COMMIT;
   ```

   Không dùng `TRUNCATE`, không dùng phiên của role cross-tenant (chỉ đọc), không tạm bỏ FORCE RLS cho việc này.
3. Đếm lại: mọi bảng `count(*) WHERE tenant_key='customer-example'` = 0 (qua role cross-tenant); tenant khác có số dòng
   không đổi so với trước (đếm tổng theo `tenant_key` trước/sau cho hai tenant thử).
4. `VACUUM (ANALYZE)` các bảng lớn.
5. Xoá file xuất ở máy vận hành (`shred` hoặc xoá trên volume mã hoá), giữ `SHA256SUMS` và bảng đếm.
6. Ghi chú: dữ liệu đã xoá vẫn còn trong backup shared tới khi hết hạn giữ bản; ghi ngày hết hạn cuối cùng vào hồ sơ.

## 11. Bằng chứng (hồ sơ ticket)

- Bảng kê bảng (mục 3), thời điểm freeze bắt đầu/kết thúc (UTC).
- Số dòng và hash từng bảng ở hai DB (V1, V2), kết quả V3–V7.
- `SHA256SUMS` của file xuất (không lưu file dữ liệu).
- Commit thay đổi placement, dòng nhật ký thay đổi production (repo openship `docs/security/change-log.md`).
- Bảng đếm trước/sau dọn, `rows_affected` từng lệnh xoá, xác nhận xoá file xuất, ngày hết hạn backup cuối.
- Người thực hiện và người duyệt từng cổng (vai trò).

## Liên quan

- [ADR 018](../adr/018-tenant-placement-tier.md), [ADR 019](../adr/019-postgres-rls-tenant-isolation.md)
- [Onboard tenant tier dedicated](tenant-placement-dedicated-tier.md) (provision, backup, offboard DB dedicated)
- [Onboard và offboard khách hàng ngoài](../operations/customer-tenant-onboarding.vi.md)
- Repo openship: `docs/security/db-access-design.md` (role `<db>_cross_tenant`, mục 19), `docs/security/change-log.md`
