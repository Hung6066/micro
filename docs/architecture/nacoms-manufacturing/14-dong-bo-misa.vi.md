# Đồng bộ MISA AMIS Kế toán và meInvoice — vận hành

Bản triển khai của [12-tich-hop-misa-amis.vi.md](12-tich-hop-misa-amis.vi.md), theo API hiện hành tại
developer.misa.vn (AMIS: `https://developer.misa.vn/apis/amiskt/v1`, meInvoice: `https://developer.misa.vn/apis/itg/meinvoice`).
Mặc định **tắt**; không gửi gì cho tới khi bật và đặt ngày bắt đầu.

## 1. Commerce gửi gì

| Sự kiện trong Commerce | AMIS Kế toán | meInvoice |
|---|---|---|
| Đơn công ty chuyển sang *đã giao* (`shipped`) | Chứng từ bán hàng chưa thu tiền (voucher_type 13, reftype 3530): Nợ 131 / Có TK doanh thu của mặt hàng (5112 với thành phẩm), thuế 33311 | Hóa đơn GTGT, ký HSM (SignType 2) |
| Đơn cá nhân đã giao | Chỉ khi có mã khách lẻ (`RetailCustomerCode`) | Có (mặc định), người mua = tên/MST trong hồ sơ |
| Tiền về (sao kê ngân hàng, thanh toán ghi nhận) | Thu tiền gửi (1500, Nợ 11211 / Có 131); đơn COD → Thu tiền mặt (1010, Nợ 1111 / Có 131) | — |
| Công ty chưa có trong AMIS | Tạo khách hàng (mã = MST, hoặc mã ERP nếu đã đặt) trước chứng từ đầu tiên | — |

- Giá trên web đã gồm VAT. Mỗi dòng: tiền trước thuế = giá gồm thuế / (1 + thuế suất), làm tròn đồng; thuế = phần còn lại. Tổng chứng từ = đúng số tiền khách trả.
- Phí vận chuyển là một dòng dịch vụ riêng (mã dịch vụ AMIS cấu hình ở `ShippingItemCode`).
- Chỉ đơn **đặt** từ ngày `SyncFrom` và tiền **nhận** từ ngày đó mới được gửi — số liệu cũ kế toán đã nhập tay không bị gửi lại.
- Chứng từ AMIS là **đề nghị**: kế toán vào AMIS → Tiện ích → *Sinh chứng từ từ đề nghị lập CT kế toán* để sinh chứng từ thật. Kết quả nhận qua callback; nếu callback lỡ, Commerce tự đọc danh sách lỗi của AMIS sau 30 phút.
- Mỗi chứng từ có một mã (`org_refid` / `RefID`) cố định: gửi lại không tạo bản trùng. meInvoice báo trùng RefID thì Commerce tra lại số hóa đơn đã phát hành.
- Lỗi dữ liệu (chưa gắn mã hàng, thiếu mã dịch vụ vận chuyển, AMIS từ chối) dừng chứng từ đó với thông báo đọc được; lỗi tạm thời (mạng, giới hạn tần suất) tự thử lại, giãn dần tới 6 giờ, tối đa 8 lần.

## 2. Dữ liệu AMIS của Nacoms (đọc 05/12/2026)

- Tài khoản ngầm định: bán chưa thu 131/5111, thu theo hóa đơn 1111 hoặc 11211/131, xuất kho bán 632.
- Mặt hàng có tài khoản riêng: thành phẩm kho TP, 155, doanh thu **5112**, giá vốn 632, VAT 8 %. Mã hàng AMIS tách theo quy cách (XOAI150, XOAI300, CHANH200, TAC150, thom500…) — **khác SKU web**, nên phải gắn mã (mục 4).
- Kho: CCDC, GC, HH, NVL, TP. Khách hàng: mã = MST. Chưa có mã khách lẻ.
- Chi nhánh AMIS: `70dead82-aa6c-47cc-81f7-d202a3218d60` (mặc định của `BranchId`).

## 3. Bật lên production

### 3.1 Trong MISA

1. AMIS Kế toán → Các tiện ích và thiết lập → Kết nối ứng dụng → API kết nối: tick *Cho phép đẩy dữ liệu từ phần mềm khác qua kết nối API lên AMIS Kế toán*; tạo **mã kết nối** (access code) bằng tài khoản quản trị.
2. developer.misa.vn: ứng dụng AMIS đã có **ClientID**; khai báo URL callback
   `https://web.nacoms.com.vn/api/v1/commerce/webhooks/misa-amis` (POST, ký HMAC-SHA256 bằng ClientID).
3. meInvoice: ứng dụng có **ClientID + ClientSecret**; một tài khoản meInvoice dùng cho tích hợp (không bật 2FA);
   chứng thư số ký **HSM** (eSign nâng cao/…) — nếu chỉ có USB token, API phát hành một bước không dùng được.
   Ghi lại **ký hiệu hóa đơn** đang dùng (ví dụ `1C26T..`).
4. Kế toán tạo trong AMIS: mã dịch vụ *Phí vận chuyển* (loại dịch vụ, TK 5113) và, nếu muốn đẩy đơn cá nhân, mã khách lẻ.

### 3.2 GitHub (repo micro) — không ghi vào repo, không dán vào chat

Secrets:

| Secret | Giá trị |
|---|---|
| `MICRO_COMMERCE_MISA_AMIS_CLIENT_ID` | ClientID ứng dụng AMIS |
| `MICRO_COMMERCE_MISA_AMIS_ACCESS_CODE` | Mã kết nối AMIS |
| `MICRO_COMMERCE_MISA_MEINVOICE_CLIENT_ID` | ClientID ứng dụng meInvoice |
| `MICRO_COMMERCE_MISA_MEINVOICE_CLIENT_SECRET` | ClientSecret meInvoice |
| `MICRO_COMMERCE_MISA_MEINVOICE_USERNAME` / `_PASSWORD` | Tài khoản meInvoice dùng cho tích hợp |

Variables:

| Variable | Ví dụ / mặc định |
|---|---|
| `MICRO_COMMERCE_MISA_AMIS_BANK_ACCOUNT` | Số tài khoản nhận chuyển khoản (đúng như trong AMIS) |
| `MICRO_COMMERCE_MISA_AMIS_SHIPPING_ITEM_CODE` | Mã dịch vụ phí vận chuyển |
| `MICRO_COMMERCE_MISA_AMIS_RETAIL_CUSTOMER_CODE` | Mã khách lẻ (trống = không đẩy đơn cá nhân vào AMIS) |
| `MICRO_COMMERCE_MISA_AMIS_ORG_COMPANY_CODE` | `nacoms` |
| `MICRO_COMMERCE_MISA_AMIS_BRANCH_ID` | mặc định chi nhánh ở mục 2 |
| `MICRO_COMMERCE_MISA_AMIS_SALE_WITH_OUTWARD` | `false` (đặt `true` nếu muốn AMIS đề nghị luôn phiếu xuất kho) |
| `MICRO_COMMERCE_MISA_MEINVOICE_INV_SERIES` | Ký hiệu hóa đơn |
| `MICRO_COMMERCE_MISA_MEINVOICE_SEND_EMAIL` | `false` |
| `MICRO_COMMERCE_MISA_AMIS_ENABLED`, `MICRO_COMMERCE_MISA_MEINVOICE_ENABLED` | `true` cho phần muốn bật |
| `MICRO_COMMERCE_MISA_SYNC_FROM` | Ngày bắt đầu, ví dụ `2026-12-10T00:00:00+07:00` |
| `MICRO_COMMERCE_MISA_ENABLED` | `true` — đặt **cuối cùng** |

Đổi biến/secret cần một lần đồng bộ env (deploy CommerceService) mới tới pod.

### 3.3 Thứ tự

1. Đặt secrets + variables, **chưa** đặt `MICRO_COMMERCE_MISA_ENABLED`.
2. Operator → Bán hàng → **Đồng bộ MISA** → tab *Mã hàng AMIS*: gắn mã AMIS cho từng SKU đang bán (chọn mã sẽ tự lấy ĐVT, kho, TK doanh thu từ AMIS). Bấm *Kiểm tra kết nối* (chạy được cả khi `MICRO_COMMERCE_MISA_ENABLED` chưa bật, chỉ cần `..._AMIS_ENABLED`/`..._MEINVOICE_ENABLED` và secret).
3. Thử trên **database AMIS thử nghiệm** (AMIS → Tạo dữ liệu mới) và tài khoản meInvoice sandbox nếu MISA cấp: đặt mã kết nối của DB thử, `SYNC_FROM` = hôm nay, bật, giao một đơn thử, kiểm tra đề nghị chứng từ và hóa đơn nháp.
4. Đổi sang mã kết nối DB thật, chọn `SYNC_FROM` (ngày bắt đầu không nhập tay nữa), bật `MICRO_COMMERCE_MISA_ENABLED`.

## 4. Vận hành hằng ngày

- **Đồng bộ MISA → Chứng từ đã gửi**: lọc theo hệ thống/trạng thái. *chờ gửi* → *đã gửi, chờ AMIS* → *xong*; *lỗi* có lý do và nút **Gửi lại**.
- Lỗi `ItemNotMapped`: gắn mã ở tab *Mã hàng AMIS* — các chứng từ đang chờ mã đó tự gửi lại.
- Lỗi `IsCreatedVoucher` được coi là xong (kế toán đã sinh chứng từ từ lần gửi trước).
- Kế toán vẫn dùng **Xuất cho MISA** (CSV) cho kỳ trước `SYNC_FROM` hoặc khi tắt đồng bộ.
- Tắt khẩn: đặt `MICRO_COMMERCE_MISA_ENABLED=false` và đồng bộ env; hàng chờ giữ nguyên, bật lại sẽ gửi tiếp.

## 5. Chưa làm / cần xác nhận với MISA

- Cập nhật khách hàng đã có trong AMIS (API chỉ tạo mới) — đổi tên/địa chỉ vẫn sửa trong AMIS.
- Hóa đơn điều chỉnh/thay thế, hàng bán trả lại, giảm giá (từ 15/12/2026 cần `AdjustReplaceReasonCode`) — làm trong meInvoice/AMIS.
- Định dạng `InvTemplateNo` (đang gửi `1`) và host sandbox meInvoice: xác nhận khi thử ở mục 3.3.
