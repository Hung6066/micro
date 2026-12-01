---
title: Nacoms Manufacturing glossary
type: architecture
area: platform
owner: Sản phẩm Manufacturing
status: draft
classification: internal
last_reviewed: 2026-08-26
review_cycle: 6m
---

# Nacoms Manufacturing glossary

- **Lot**: đơn vị truy xuất vật lý; có trạng thái chất lượng và genealogy.
- **ProductionOrder**: nhu cầu sản xuất đã phê duyệt, snapshot recipe/routing version.
- **ProductionBatch**: lần thực thi thực tế của một order; ghi nhận operator, machine, input/output.
- **LotTransformation**: quan hệ nhiều-nhiều giữa lot input và lot output ở một operation.
- **Disposition**: `Quarantine`, `Released`, `Hold`, `Rejected`, `Rework`.
- **Yield**: `released good output / approved input`; không đồng nghĩa OEE.
- **Loss**: chênh lệch đã đo và phân loại; không phải điều chỉnh tồn kho.
- **ATP**: lượng thành phẩm `Released` có thể hứa bán sau reservation và ràng buộc hạn dùng.
