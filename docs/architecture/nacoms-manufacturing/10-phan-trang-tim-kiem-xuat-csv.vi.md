# Phân trang, tìm kiếm và xuất CSV (kế hoạch 2.4, 2.5)

Áp dụng cho các danh sách vận hành chính của ManufacturingService. Mã: `ManufacturingListHttp`,
`ExportEndpoints`, `ManufacturingListQueries.cs` (`IManufacturingListStore`).

## Phân trang và tìm kiếm (2.5)

| Tham số | Ý nghĩa |
|---|---|
| `page` | Số trang, từ 1. Có `page` thì trả về dạng phân trang. |
| `pageSize` | Mặc định 50 (`HisHopePaginationDefaults.DefaultPageSize`), tối đa 200. |
| `q` | Tìm không phân biệt hoa thường, dạng "chứa", trên mã/số/SKU/tên của danh sách. `%` và `_` được hiểu là ký tự thường. |
| `limit` | Giữ nguyên cho kiểu cũ (không có `page`). |
| Bộ lọc cũ | Giữ nguyên (`status`, `sku`, `disposition`, `active`, ...). |

**Một cách duy nhất cho mọi danh sách:** có `page` thì trả về `PagedResult<T>`:

```json
{ "items": [...], "totalCount": 1234, "page": 2, "pageSize": 50,
  "totalPages": 25, "hasNextPage": true, "hasPreviousPage": true }
```

Không có `page` thì vẫn là mảng JSON như cũ (tối đa `limit` dòng). Không có cả `page` lẫn `q` thì
vẫn chạy đúng truy vấn cũ, nên giao diện hiện tại không phải sửa.

**Vì sao chọn envelope thay vì mảng + header `X-Total-Count`/`Link`:** `PagedResult<T>` là hợp đồng
phân trang chung của mọi API His.Hope (audit trail đã dùng); tổng số đi cùng dữ liệu nên không cần
`Access-Control-Expose-Headers` ở gateway và không bị proxy hoặc lời gọi chỉ đọc body của Angular làm
mất; client chủ động bật bằng `page` nên client cũ không bị ảnh hưởng. Lưu ý: lô, máy, công thức,
lệnh bảo trì, giao dịch kho và kiểm tra chất lượng theo lô trước đây nhận `page` để bỏ qua dòng và
trả mảng; giờ `page` trả envelope. Không client nào trong repo gửi `page` cho các API này.

Thứ tự luôn ổn định (thứ tự tự nhiên của danh sách, sau đó `id`); lọc, tìm, đếm và phân trang chạy
trong PostgreSQL.

Danh sách: `lots`, `production-orders`, `production-batches`, `deviations`, `capas`,
`purchase-orders`, `suppliers`, `supplier-rfqs`, `recipes`, `product-specifications`,
`quality-inspections` (mới, toàn tenant; `lotId`, `status`), `lots/{lotId}/quality-inspections`,
`quality-samples`, `maintenance-work-orders`, `machines`, `materials`, `products`,
`inventory-transactions` (mới, toàn tenant; `lotId`, `transactionType`),
`lots/{lotId}/inventory-transactions`.

## Xuất CSV (2.4)

`GET /api/v1/manufacturing/{list}.csv`, cùng bộ lọc với danh sách (không dùng `q`/phân trang):

| URL | Quyền |
|---|---|
| `lots.csv?sku=&disposition=` | `inventory.manage` **hoặc** `quality.inspect` |
| `production-orders.csv?status=` | `production.execute` |
| `production-batches.csv?status=` | `production.execute` |
| `quality-inspections.csv?lotId=&status=` | `quality.inspect` |
| `deviations.csv?productionBatchId=&status=` | `quality.inspect` |
| `capas.csv?status=` | `quality.inspect` |
| `purchase-orders.csv?status=` | `procurement.manage` |

File: UTF-8 có BOM, xuống dòng CRLF; phần đầu gồm tiêu đề, tenant, người xuất (người đăng nhập),
thời điểm UTC, từng bộ lọc đã dùng, số dòng; ô văn bản bắt đầu bằng `= + - @`, tab hoặc CR được thêm
dấu `'`. Tối đa 50.000 dòng, đọc từng khối 1.000 dòng và ghi thẳng ra response (vượt quá thì có dòng
"Đã cắt bớt"). Mỗi lần xuất ghi một dòng audit `Export` (entity type `ManufacturingExport`, chi tiết
JSON gồm danh sách, bộ lọc, số dòng, có bị cắt hay không) vào chuỗi băm của tenant trước khi gửi file.

"Hoặc" giữa hai quyền: chính sách ASP.NET Core là "và", nên filter `RequireAnyPermission` hỏi
`IAuthorizationService` từng chính sách `Permission:{code}` có sẵn; quyền đầu tiên đạt thì cho qua,
không đạt quyền nào thì 403.
