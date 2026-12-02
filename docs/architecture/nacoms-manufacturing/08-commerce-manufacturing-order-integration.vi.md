---
title: 08 — Tích hợp Commerce Order với Manufacturing Allocation
type: architecture
area: platform
owner: Sản phẩm Manufacturing
status: draft
classification: internal
last_reviewed: 2026-12-02
review_cycle: 6m
---

# 08 — Tích hợp Commerce Order với Manufacturing Allocation

## Quyết định

Commerce không gọi trực tiếp database hoặc endpoint nội bộ của Manufacturing.
Sau khi order được chấp nhận, Commerce ghi một message outbox cùng transaction với
order. Outbox publisher phát fact `Commerce.OrderPlaced.v1`; Manufacturing nhận
fact và tạo reservation/allocation theo tenant, SKU và quantity.

## Contract hiện tại

Contract dùng chung nằm tại `His.Hope.Contracts.Commerce.CommerceOrderPlacedV1` và
bao gồm:

- `eventId`, `schemaVersion`, `occurredAt`;
- `orderId`, `tenantKey`, `buyerUserId`, `totalAmount`;
- line items: `productId`, `sku`, `quantity`, `unitPrice`;
- `correlationId` và `causationId`.

`CommerceOrderEventFactory` chuyển `OrderDto` sang contract này. Contract không
phụ thuộc RabbitMQ để có thể dùng lại cho HTTP replay, test và các transport khác.

## Idempotency và failure semantics

1. Commerce tạo `orderId` ổn định và ghi order + outbox trong một transaction.
2. Publisher có retry/backoff, không tạo event mới khi retry.
3. Manufacturing lưu receipt theo `(eventId, orderId)` hoặc khóa tương đương.
4. Event trùng chỉ trả lại kết quả allocation trước đó, không trừ ATP lần hai.
5. Nếu ATP không đủ, Manufacturing phát trạng thái allocation thất bại; Commerce
   không tự ghi thành công giả.

## Checkpoint triển khai

- [x] Shared `Commerce.OrderPlaced.v1` contract.
- [x] Factory map từ Commerce order.
- [x] Contract serialization test.
- [x] Commerce persistent order/outbox adapter và migration.
- [x] Commerce persistent store trở thành source of truth cho orders và order status.
- [x] Commerce outbox worker/RabbitMQ publisher (feature-flag `Outbox:Enabled`).
- [x] Manufacturing consumer tạo allocation idempotent (feature-flag `Consumers:CommerceOrdersEnabled`).
- [x] End-to-end RabbitMQ test: `CommerceOrderRabbitMqTests` và runtime smoke
  `scripts/config/smoke-commerce-manufacturing.ps1`.
- [x] Commerce persistent cart/profile/notification/RFQ adapters và migrations;
  API đọc/ghi các aggregate này từ PostgreSQL theo tenant/user scope.
- [x] Commerce catalog persistence và bootstrap migration; catalog được hydrate từ
  PostgreSQL trước khi phục vụ products/orders.

Order, order status, cart, profile, notification, RFQ và catalog hiện đọc/ghi từ
PostgreSQL; `CommerceStore` chỉ giữ bản hydrate trong process để phục vụ tính giá và
validation nhanh.
Worker và consumer đã được bật trong Docker runtime, và smoke script chứng minh
order event đi qua RabbitMQ, allocation được tạo, rồi duplicate replay không tạo
reservation thứ hai.

## Chuẩn hóa nhà máy ↔ web (2026-12-02)

### Ai sở hữu dữ liệu nào

| Dữ liệu | Nguồn gốc | Bên còn lại |
|---|---|---|
| SKU, tên sản phẩm, đơn vị gốc, còn sản xuất hay không | ManufacturingService (`products`) | Commerce giữ bản sao chỉ đọc `commerce_manufacturing_products` |
| Giá lẻ/sỉ, mô tả, ảnh, danh mục, quy cách, đơn vị bán, bật/tắt bán | CommerceService (`commerce_products`) | — |
| Giữ hàng (reservation) cho đơn | ManufacturingService | Commerce ghi `FulfillmentStatus` trên đơn |
| Trạng thái thương mại của đơn (pending/confirmed/shipped/cancelled) | CommerceService, do operator quyết | — |

Quy tắc:

- Commerce chỉ tạo sản phẩm bán cho SKU **có và đang hoạt động** trong bản sao danh mục nhà máy
  (`sku_not_in_manufacturing`, `sku_inactive_in_manufacturing`, `manufacturing_catalog_not_synced`).
- Nhà máy ngừng một SKU (`Active = false`) thì Commerce tự tắt bán sản phẩm đó; bật lại do operator.
- SKU không đổi được sau khi tạo; Commerce lưu đúng cách viết SKU của nhà máy.

### Sự kiện (exchange `his-hope.manufacturing`)

| Routing key | Hướng | Contract |
|---|---|---|
| `Commerce.OrderPlaced.v1` | Commerce → Manufacturing | `CommerceOrderPlacedV1`; dòng đơn có thêm `uom` (đơn vị khách đặt, mã UOM của nhà máy) |
| `Manufacturing.ProductChanged.v1` | Manufacturing → Commerce | `ManufacturingProductChangedV1`, phát cùng transaction khi tạo/sửa sản phẩm |
| `Manufacturing.CommerceOrderAllocation.v1` | Manufacturing → Commerce | `ManufacturingOrderAllocationResultV1`: `allocated` hoặc `rejected` + `reason`, `failedSku` |

Commerce nhận hai sự kiện của Manufacturing qua queue `commerce.manufacturing-events.v1`
(cờ `Consumers:ManufacturingEventsEnabled`), idempotent qua inbox và bỏ qua sự kiện cũ hơn trạng thái đang có.

### Giữ hàng: tất cả hoặc không

- Số lượng được quy đổi từ `uom` của dòng đơn sang đơn vị gốc của sản phẩm theo bảng `uom_conversions`
  (chiều thuận hoặc nghịch). Dòng không có `uom` (sự kiện cũ) giữ nguyên số lượng.
- Một dòng không đáp ứng được (`insufficient_atp`, `product_not_found`, `product_inactive`,
  `uom_conversion_missing`) thì **không giữ dòng nào**, nhà máy phát `rejected` và saga kết thúc bình thường.
  Trước đây trường hợp này ném lỗi và message rơi vào DLQ mà Commerce không biết.
- Commerce ghi `FulfillmentStatus` = `awaiting_allocation` → `allocated` / `allocation_failed` (+ lý do)
  và gửi thông báo cho khách. Trạng thái thương mại của đơn không tự đổi.

### Bật lần đầu (backfill bản sao danh mục)

1. Deploy ManufacturingService và CommerceService (migration `AddCommerceProductMedia`, `AddCommerceCatalogStandard`).
2. Với mỗi tenant: `POST /api/v1/manufacturing/products/republish` (token operator của tenant) để phát lại toàn bộ sản phẩm.
3. Kiểm tra `GET /api/v1/commerce/admin/products` trả `manufacturingCatalogSynced: true` và mỗi sản phẩm bán có `linkedToManufacturing: true`.
4. Đặt `salesUomCode` cho sản phẩm bán và khai báo quy đổi (ví dụ `bag` → `kg`) ở nhà máy trước khi khách đặt theo đơn vị đó.

- [x] Contract và sự kiện hai chiều.
- [x] Quy đổi đơn vị và giữ hàng tất cả-hoặc-không.
- [x] Bản sao danh mục nhà máy, kiểm SKU khi tạo sản phẩm bán, tự tắt khi nhà máy ngừng SKU.
- [x] Trạng thái giữ hàng trên đơn + thông báo khách.
- [ ] Màn hình operator: chọn SKU từ danh mục nhà máy, xem trạng thái giữ hàng của đơn.
