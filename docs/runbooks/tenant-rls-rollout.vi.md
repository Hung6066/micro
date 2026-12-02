---
title: "Rollout RLS theo tenant (ADR 019 P2)"
type: runbook
area: data
owner: Vận hành hạ tầng
status: draft
classification: internal
last_reviewed: 2026-12-02
review_cycle: 6m
---

# Rollout RLS theo tenant (ADR 019 P2)

Đưa Postgres RLS (lớp chặn thứ hai cho cách ly tenant, [ADR 019](../adr/019-postgres-rls-tenant-isolation.md))
lên production cho một service, bắt đầu từ ManufacturingService. Làm tương tự cho CommerceService, ContentService.

## 0. Bối cảnh cần nhớ

- Service chạy **bằng chính role owner của bảng** (Vault dynamic user, `SET role = osown_<hash>`). Vì vậy RLS chỉ
  có tác dụng khi bảng được `FORCE ROW LEVEL SECURITY`. Không cấp `BYPASSRLS` cho ai.
- Có hai công tắc (`TenantRls`):
  - `Enabled`: mỗi kết nối EF Core chạy `set_config('app.tenant_key', …)` khi mở. Vô hại khi chưa enforce.
  - `Enforce`: khi chạy migration (lúc khởi động), `TenantRlsStateApplier` bật `ENABLE + FORCE` cho mọi bảng theo
    tenant, hoặc tắt nếu false. Mặc định theo `Enabled`. Nếu `Enforce=true` mà `Enabled=false`, service từ chối khởi động.
- Migration `AddTenantRlsPolicies` chỉ tạo policy, không bật RLS: deploy migration không thể làm service mất dữ liệu.
- Job fan-out (lifecycle automation) tìm tenant bằng kết nối **cross-tenant** chỉ đọc: Vault role
  `database/roles/<osdb>-cross-tenant` (group `<osdb>_cross_tenant`, đã tạo trên cả 4 DB ngày 2026-12-02, policy runtime
  `micro-<short>-runtime` đã được đọc creds này). Nếu không cấu hình, job chỉ xử lý `TenantRls:FallbackTenants`.

## 1. Điều kiện trước

1. Code P1 (+ P2: kết nối cross-tenant qua Vault, sửa write buffer) đã có trên `developer` và đã deploy **với cờ tắt**:
   migration `AddTenantKeyToChildTables` + `AddTenantRlsPolicies` đã chạy.
2. Kiểm tra trên DB (superuser, chỉ đọc):
   ```sql
   SELECT count(*) FILTER (WHERE relrowsecurity) AS enabled, count(*) AS tables
     FROM pg_class c WHERE EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation');
   ```
   Kỳ vọng: `tables` = số bảng theo tenant (Manufacturing: 51), `enabled` = 0.
3. `pwsh scripts/ci/check-tenant-rls.ps1 -Strict -Service ManufacturingService` → 0 gap.
4. Không có deploy hoặc restart openship-api đang chạy; ngoài khung 17:00–21:59Z; báo các phiên khác.
5. Baseline 24 h trong Grafana: p50/p95 latency và tỉ lệ lỗi 5xx của service; số message DLQ của các consumer.

## 2. Bước A: Enabled=true, Enforce=false (một ngày)

1. Đặt env của service qua Openship (project micro): `TenantRls__Enabled=true`, `TenantRls__Enforce=false`,
   `TenantRls__CrossTenantVaultRole=<osdb>-cross-tenant` (tên khoá chính xác theo bản code P2).
2. Deploy service. Khi khởi động, applier ghi log trạng thái: không bảng nào bị bật (vì `Enforce=false`).
3. Kiểm tra:
   - Log có `set_config` (hoặc metric của interceptor) và không có lỗi kết nối.
   - Latency so với baseline: p95 tăng < 5 %. Nếu có độ trễ ~40 ms ở query lớn, kiểm tra bản sửa write buffer (P2).
   - Job automation chạy và ghi số tenant tìm được qua kết nối cross-tenant.

## 3. Bước B: Enforce=true

1. Đổi env `TenantRls__Enforce=true`, deploy. Applier bật `ENABLE + FORCE` (chỉ bảng chưa ở trạng thái đó) dưới
   advisory lock migration; nó từ chối nếu bảng nào thiếu policy.
2. Kiểm tra ngay sau deploy:
   - Truy vấn ở bước 1.2: `enabled` = `tables`, và `relforcerowsecurity` = true cho mọi bảng đó.
   - Smoke test qua API cho 2 tenant khác nhau: mỗi tenant chỉ thấy dữ liệu của mình; id của tenant khác trả 404.
   - Không có request nào trả rỗng bất thường: so số dòng trả về của các endpoint list chính với baseline.
   - Advisor trong Database Access không còn `tenant_table_without_rls` cho DB này.
   - Automation vẫn xử lý đủ tenant (log), consumer không đẩy message vào DLQ.
3. Theo dõi 24 h: latency, 5xx, DLQ, log `42501` (row-level security) trong Loki.

## 4. Rollback

Nhanh nhất, không cần deploy code: đặt `TenantRls__Enforce=false` và deploy lại env; applier tắt `FORCE` và RLS.
Khẩn cấp khi service không khởi động được (superuser, trên leader, từng bảng):

```sql
ALTER TABLE <bảng> NO FORCE ROW LEVEL SECURITY;
ALTER TABLE <bảng> DISABLE ROW LEVEL SECURITY;
```

Sau đó đặt `Enforce=false` để lần khởi động sau không bật lại. Policy có thể giữ nguyên (không có tác dụng khi RLS tắt).
Cuối cùng mới tắt `Enabled` nếu cần.

## 5. Ghi nhận

- Một dòng trong [nhật ký thay đổi bảo mật](https://github.com/hung6066/openship/blob/developer/docs/security/change-log.md)
  cho mỗi bước (A, B, rollback nếu có).
- Lưu kết quả truy vấn kiểm tra và smoke test vào bằng chứng kiểm toán (audit evidence index của openship).
- Sau khi cả Manufacturing, Commerce, Content đã enforce: chuyển `check-tenant-rls.ps1 -Strict` thành bước chặn trong CI.
