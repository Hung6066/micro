# Tích hợp MISA AMIS Kế toán (Open API "ACT") — đặc tả

> Đã triển khai theo API hiện hành (developer.misa.vn, header `ClientID`): xem [14-dong-bo-misa.vi.md](14-dong-bo-misa.vi.md). Các phần dưới về `app_id`/host cũ chỉ còn để tham khảo.

Trạng thái: **đặc tả, chưa triển khai** (2026-12-04). Hiện đã có đường xuất file CSV (`GET /commerce/admin/accounting/export/{customers|sales|receipts}`); tài liệu này mô tả đường API để thay thế việc nhập tay.

Nguồn: tài liệu chính thức [ACT Open API Help](https://actdocs.misa.vn/g2/graph/ACTOpenAPIHelp/index.html) (đã đọc gần hết, trừ ~16 KB cuối về hàm quản lý callback), [MISA Developer Portal](https://developer.misa.vn/). Điểm nào tài liệu không nêu rõ được đánh dấu **[cần xác minh]**.

## 1. Đăng ký và thông tin xác thực

| Thông tin | Ai cấp | Ghi chú |
|---|---|---|
| `app_id` | MISA (qua nhân viên kinh doanh / triển khai MISA) | Định danh ứng dụng Nacoms Commerce. Cũng là **khóa HMAC** để kiểm tra chữ ký callback — coi như bí mật. |
| `access_code` (mã kết nối) | Quản trị AMIS Kế toán của Nacoms: **Thiết lập → Kết nối ứng dụng → API kết nối** | Gắn ứng dụng với dữ liệu kế toán của Nacoms. |
| `org_company_code` | Do Nacoms tự đặt | Mã phân biệt doanh nghiệp phía đối tác, đề xuất `nacoms`. |
| URL callback (`APICallBack`) | Nacoms cung cấp cho MISA | HTTPS công khai, ví dụ `https://api.nacoms.com.vn/api/v1/commerce/integrations/misa/callback`. |

Môi trường: chính thức `https://actapp.misa.vn` (tài liệu ghi URL gốc là `"APIUrl"`) **[cần xác minh URL gốc đúng]**. Có tài khoản dùng thử 15 ngày; tài liệu không nêu host sandbox riêng **[cần hỏi MISA]**.

## 2. Lấy token

`POST {APIUrl}/api/oauth/actopen/connect`

```json
{ "app_id": "…", "access_code": "…", "org_company_code": "nacoms" }
```

Kết quả: `Success`, `ErrorCode`, `ErrorMessage`, `Data` (chuỗi JSON) gồm `access_token`, `tenant_code`, `app_name`, `expired_time`, `expired_time_ticks`. Token sống khoảng 12 giờ; lưu cache và lấy lại khi gần hết hạn hoặc khi gặp `ExpiredToken`/`InvalidToken`. Mọi lời gọi sau gửi header `X-MISA-AccessToken: <access_token>`. Ví dụ trong tài liệu bị lỗi định dạng JSON — phân tích `Data` cẩn thận.

## 3. Đẩy dữ liệu: `save`

`POST {APIUrl}/apir/sync/actopen/save` — thân gồm `app_id`, `org_company_code`, `voucher[]`, `dictionary[]`, `reference[]`. Giới hạn mỗi lần: 100 chứng từ (chỗ khác ghi 1000) và 200 danh mục **[thử để chốt]**.

`save` là **bất đồng bộ**: phản hồi chỉ có `Success`/`ErrorCode`/`ErrorMessage`; kết quả từng chứng từ về qua callback (`data_type = 1`) hoặc lấy lại bằng `get_call_back_detail_error` / `get_callback_error`.

### 3.1 Khách hàng (danh mục `dictionary_type = 1`, đối tượng)
| Trường AMIS | Nguồn Commerce |
|---|---|
| `account_object_code` | `ErpCustomerCode` của công ty (thường là MST; trống thì `Code`) |
| `account_object_name` | `LegalName` |
| `company_tax_code` | `TaxCode` (MST 10/10-3 số hoặc CCCD 12 số) |
| `address` | địa chỉ xuất hóa đơn mặc định |
| `is_customer` | `true` |
| `receive_account` | `131` **[kế toán xác nhận]** |
| `branch_id` | rỗng = trụ sở chính |

Khách lẻ không có công ty: một mã chung cấu hình được (ví dụ `KHACHLE`) trừ khi đơn có yêu cầu hóa đơn.

### 3.2 Chứng từ bán hàng (`voucher_type = 13`, `sa_voucher`)
- `reftype`: **3530** "Bán hàng hóa, dịch vụ trong nước chưa thu tiền" cho đơn công ty trả sau; **3537** (chuyển khoản) hoặc **3531** (tiền mặt) khi đã thu ngay. Không dùng 3535 trong ví dụ của tài liệu (đó là bán đại lý).
- Đầu chứng từ: `org_refid` = **id đơn Commerce** (khóa chống trùng; MISA trả `IsCreatedVoucher` nếu đã tạo), `org_refno` = số đơn (`BH-xxxxxxxx`), `refdate`/`posted_date` = ngày giao, `account_object_code`, `currency_id` = `VND`, `exchange_rate` = 1, `total_sale_amount`, `total_vat_amount`, `total_amount`, `is_paid`.
- Dòng `detail[]`: `inventory_item_code` = SKU **[mã hàng trong AMIS phải khớp SKU]**, `stock_id` **[kho nào xuất]**, `quantity`, `unit_price` (chưa VAT), `amount`, `vat_rate` (8 hoặc 10), `vat_amount`, `debit_account` 131 / `credit_account` 5111, `vat_account` 33311 **[kế toán xác nhận các tài khoản]**, `description`, `sort_order`.
- Commerce lưu giá đã gồm VAT; khi đẩy cần tách giá chưa thuế theo từng dòng (cùng quy tắc làm tròn đang dùng cho file CSV: dòng cuối nhận phần dư để tổng VAT khớp đơn).
- Hóa đơn điện tử: AMIS có thể phát hành qua meInvoice từ chứng từ này (giai đoạn 1 trong [11-cong-ty-buyer.vi.md](11-cong-ty-buyer.vi.md) mục 15.3); `inv_no`, `inv_series`, `inv_date` để trống khi gửi.

### 3.3 Thu tiền
- Tiền mặt: `voucher_type = 5` (`ca_receipt`), `reftype` **1011** "Phiếu thu tiền mặt khách hàng", `reason_type_id` **14** "Thu tiền khách hàng".
- Chuyển khoản: `voucher_type = 1` (`ba_deposit`), `reftype` **1502** "Thu tiền gửi từ khách hàng".
- `org_refid` = id bút toán thanh toán trong sổ công nợ Commerce; số tiền là trị tuyệt đối; tài khoản 1111/1121 ↔ 131 **[kế toán xác nhận]**.
- Giảm trừ công nợ (credit note): `voucher_type = 10` (`sa_discount`, reftype 3550) hoặc 12 (`sa_return`, 3542) tùy nghiệp vụ **[kế toán chọn]**.

## 4. Đọc dữ liệu từ AMIS

| Mục đích | Endpoint | Ghi chú |
|---|---|---|
| Danh mục (khách hàng, hàng hóa, kho, chi nhánh) | `POST {APIUrl}/apir/sync/actopen/get_dictionary` | `data_type`, `branch_id`, `skip`, `take` ≤ 100, `last_sync_time`; phân trang tới khi trả < `take`. Dùng để khớp công ty theo MST khi backfill và lấy `account_object_code`. |
| **Công nợ phải thu** | `POST {APIUrl}/apir/sync/actopen/get_list_acc_obj_debt` | `data_type: "0"` (phải thu); trả `account_object_code`, `debt_amount`, `invoice_debt_amount`, `organization_unit_*`. Dấu của số tiền cần kiểm tra trên dữ liệu thật (ví dụ phải trả là số âm). |
| Công nợ đã xóa | `…/get_list_acc_obj_debt_delete` | Cùng tham số. |
| Tồn kho | `…/get_list_inventory_balance` | Không dùng ở giai đoạn này. |

Đối soát hằng ngày: lấy `debt_amount` theo `account_object_code`, so với số dư sổ công nợ Commerce; lệch quá ngưỡng → cảnh báo operator; kiểm tra hạn mức dùng **số lớn hơn** của hai nguồn.

## 5. Callback

MISA gọi `POST` tới URL callback với: `success`, `error_code`, `error_message`, `signature`, `app_id`, `org_company_code`, `data_type` (1 cất, 2 xóa, 3 sửa, 6 phiếu xuất kho, 7 sinh danh mục), `data` (chuỗi JSON).

Chữ ký: `signature` = HMAC-SHA256 của `data`, khóa là `app_id` (ví dụ là 64 ký tự hex). **[cần xác minh]** byte được ký (chuỗi `data` nguyên văn?) và dạng mã hóa (hex thường?) bằng hàm demo `"APIUrl"/api/oauth/actopensupport/get_signature` với tài khoản thử — không dùng hàm demo ở production. Mã lỗi callback quan sát được: `98` (timeout khi gọi callback của khách), `99` (lỗi khi gọi callback).

Thiết kế phía Commerce:
- Endpoint ẩn danh `POST /api/v1/commerce/integrations/misa/callback`, kiểm tra `app_id` và chữ ký (so sánh thời gian cố định) trước khi đọc `data`; sai → 401, không ghi gì.
- Ghi kết quả vào bảng `commerce_accounting_sync` (mỗi `org_refid` một dòng: trạng thái `pending/succeeded/failed`, mã lỗi, số chứng từ AMIS); idempotent theo (`org_refid`, `data_type`).
- Không tin callback để đổi số tiền; chỉ cập nhật trạng thái đồng bộ.

## 6. Thiết kế đồng bộ trong Commerce

- Cổng `IAccountingSync` với adapter `MisaAmisApiSync` (đường chính) và `MisaFileExport` (đã có, dự phòng). Chọn bằng `Commerce:Accounting:Provider` = `file` | `misa-amis`.
- Nguồn sự kiện: outbox Commerce đã có các mốc — công ty kích hoạt/sửa (khách hàng), đơn chuyển `shipped` (bút toán `invoice` → chứng từ bán hàng), bút toán `payment`/`credit_note` (thu tiền / giảm trừ). Worker gom tối đa 100 chứng từ mỗi lần `save`.
- Mỗi bản ghi đồng bộ có `org_refid` cố định nên gửi lại an toàn; `IsCreatedVoucher` coi là thành công.
- Lỗi `ExpiredToken`/`InvalidToken` → lấy token mới rồi thử lại; `InvalidAppID`, `InvalidAccessToken`, `AppIDDisconnect`, `DBAmisNotConnectDBACT` → dừng đồng bộ, báo operator (cấu hình hỏng); `InvalidParam` → đánh dấu bản ghi lỗi, không thử lại tự động.
- Bí mật (`app_id`, `access_code`) đặt trong Vault; không ghi log thân yêu cầu có thông tin này.
- Metric: số chứng từ chờ/đã đồng bộ/lỗi, tuổi bản ghi chờ lâu nhất; cảnh báo khi có lỗi > 1 giờ.

## 7. Việc cần Nacoms làm trước khi code

1. Liên hệ MISA đăng ký Open API cho AMIS Kế toán, nhận `app_id`, hỏi host sandbox và giới hạn tần suất.
2. Quản trị AMIS tạo `access_code` (Thiết lập → Kết nối ứng dụng → API kết nối).
3. Kế toán xác nhận: tài khoản (131, 5111, 33311, 1111, 1121), `reftype` cho từng hình thức thu, kho xuất (`stock_id`), cách xử lý giảm trừ, mã khách lẻ chung.
4. Đối chiếu mã hàng AMIS với SKU Commerce (hoặc cho phép bảng ánh xạ).
5. Cung cấp URL callback công khai cho MISA.
