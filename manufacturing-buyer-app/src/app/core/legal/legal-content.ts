/*
 * DRAFT FOR NACOMS' LEGAL REVIEW (bản nháp chờ Nacoms rà soát pháp lý).
 * Policy texts of the storefront, Vietnamese (primary) and English. They state only the business
 * facts Nacoms supplied; every merchant value comes from MERCHANT, so a confirmed value (bank
 * account, registration issuer) appears here without editing the text. Change LEGAL_TERMS_VERSION
 * and LEGAL_EFFECTIVE_DATE in merchant.ts whenever a text changes in substance.
 */
import { LegalPageId, MERCHANT, formatLegalDate, hasBankAccount } from "./merchant";

export type LegalLocale = "vi" | "en";

export interface LegalSection {
  heading: string;
  paragraphs?: readonly string[];
  bullets?: readonly string[];
  /** Numbered steps, rendered as an ordered list after the paragraphs. */
  steps?: readonly string[];
}

export interface LegalDocument {
  title: string;
  summary: string;
  sections: readonly LegalSection[];
}

const m = MERCHANT;
const registered = formatLegalDate(m.registeredOn);

function merchantLineVi(): string {
  return `${m.legalName} (${m.internationalName}), mã số doanh nghiệp/mã số thuế ${m.enterpriseCode}, hoạt động từ ${registered}, trụ sở tại ${m.address}.`;
}

function merchantLineEn(): string {
  return `${m.legalName} (${m.internationalName}), enterprise and tax code ${m.enterpriseCode}, operating since ${registered}, head office at ${m.address}.`;
}

function contactBulletsVi(): string[] {
  return [
    `Bộ phận Chăm sóc khách hàng — e-mail: ${m.complaints.email}`,
    `Hotline: ${m.complaints.hotline}`,
    `Địa chỉ: ${m.address}`,
  ];
}

function contactBulletsEn(): string[] {
  return [
    `Customer Care Department — e-mail: ${m.complaints.email}`,
    `Hotline: ${m.complaints.hotline}`,
    `Address: ${m.address}`,
  ];
}

function bankTransferVi(): string {
  const a = m.bankAccount;
  if (hasBankAccount(a)) {
    const branch = a.branch ? `, chi nhánh ${a.branch}` : "";
    return `Tài khoản nhận chuyển khoản: ${a.accountName}, số tài khoản ${a.accountNumber}, ngân hàng ${a.bankName}${branch}. Vui lòng ghi mã đơn hàng trong nội dung chuyển khoản.`;
  }
  return "Nacoms gửi thông tin tài khoản nhận chuyển khoản cho bạn khi xác nhận đơn hàng. Vui lòng ghi mã đơn hàng trong nội dung chuyển khoản.";
}

function bankTransferEn(): string {
  const a = m.bankAccount;
  if (hasBankAccount(a)) {
    const branch = a.branch ? `, ${a.branch} branch` : "";
    return `Bank account for transfers: ${a.accountName}, account number ${a.accountNumber}, ${a.bankName}${branch}. Please put the order code in the transfer description.`;
  }
  return "Nacoms sends you the bank account details when it confirms your order. Please put the order code in the transfer description.";
}

const vi: Record<LegalPageId, () => LegalDocument> = {
  terms: () => ({
    title: "Điều khoản sử dụng",
    summary:
      "Điều kiện sử dụng website và ứng dụng mua hàng Nacoms, áp dụng cho mọi người truy cập và người mua.",
    sections: [
      {
        heading: "1. Chủ sở hữu website",
        paragraphs: [
          `Website và ứng dụng mua hàng Nacoms do ${merchantLineVi()} sở hữu và vận hành. Người đại diện theo pháp luật: ${m.legalRepresentative}.`,
          "Khi truy cập, sử dụng website hoặc đặt hàng, bạn đồng ý với Điều khoản sử dụng này cùng các chính sách đặt hàng, thanh toán, vận chuyển, đổi trả và hoàn tiền, xử lý hàng lỗi, giải quyết khiếu nại và bảo mật thông tin được công bố trên website.",
        ],
      },
      {
        heading: "2. Tài khoản",
        bullets: [
          "Bạn cần đăng nhập để đặt hàng, gửi yêu cầu báo giá và theo dõi đơn hàng.",
          "Bạn chịu trách nhiệm giữ bí mật thông tin đăng nhập và về các hoạt động thực hiện bằng tài khoản của mình. Hãy báo ngay cho Nacoms khi nghi ngờ tài khoản bị truy cập trái phép.",
          "Người mua cho công ty chỉ được đặt hàng nhân danh công ty khi được công ty mời và phân quyền. Công ty khách hàng chịu trách nhiệm về việc phân quyền cho thành viên của mình.",
          "Thông tin bạn cung cấp (họ tên, số điện thoại, tên công ty, mã số thuế, địa chỉ) phải chính xác và được cập nhật khi thay đổi.",
        ],
      },
      {
        heading: "3. Thông tin sản phẩm và giá",
        bullets: [
          "Nacoms mô tả sản phẩm (thành phần, quy cách, khối lượng, hạn sử dụng, hướng dẫn bảo quản) trung thực theo nhãn hàng hóa. Hình ảnh mang tính minh họa; trái cây sấy từ nguyên liệu tự nhiên có thể khác nhau đôi chút về màu sắc và hình dạng giữa các lô.",
          "Giá niêm yết bằng đồng Việt Nam. Giá sỉ có thể khác nhau theo hạng khách hàng hoặc theo báo giá đã được chấp nhận.",
          "Giá hàng hóa, thuế giá trị gia tăng, phí vận chuyển và tổng số tiền phải thanh toán được hiển thị trước khi bạn xác nhận đặt hàng.",
        ],
      },
      {
        heading: "4. Đặt hàng và hình thành hợp đồng",
        paragraphs: [
          "Đơn hàng bạn gửi là đề nghị mua hàng. Hợp đồng mua bán được hình thành khi Nacoms xác nhận đơn hàng. Quy trình chi tiết được nêu tại Chính sách đặt hàng.",
        ],
      },
      {
        heading: "5. Hành vi không được phép",
        bullets: [
          "Sử dụng website cho mục đích trái pháp luật, gian lận hoặc mạo danh người khác.",
          "Can thiệp, dò quét, làm gián đoạn hệ thống hoặc truy cập trái phép vào dữ liệu không thuộc quyền của bạn.",
          "Thu thập dữ liệu từ website bằng công cụ tự động khi chưa được Nacoms đồng ý bằng văn bản.",
          "Đặt hàng hoặc yêu cầu báo giá không có ý định giao dịch thật.",
        ],
      },
      {
        heading: "6. Quyền sở hữu trí tuệ",
        paragraphs: [
          "Tên thương mại, nhãn hiệu, hình ảnh, bài viết và nội dung trên website thuộc quyền của Nacoms hoặc của bên đã cấp phép cho Nacoms. Không được sao chép, sử dụng cho mục đích thương mại khi chưa được Nacoms đồng ý.",
        ],
      },
      {
        heading: "7. Trách nhiệm",
        paragraphs: [
          "Nacoms nỗ lực duy trì website hoạt động liên tục và chính xác nhưng có thể tạm gián đoạn để bảo trì hoặc do sự kiện bất khả kháng. Các điều khoản này không loại trừ hoặc hạn chế quyền của người tiêu dùng theo pháp luật về bảo vệ quyền lợi người tiêu dùng.",
        ],
      },
      {
        heading: "8. Thay đổi điều khoản",
        paragraphs: [
          "Nacoms có thể cập nhật điều khoản và chính sách. Mỗi bản cập nhật được công bố trên website kèm phiên bản và ngày hiệu lực. Đơn hàng đã đặt áp dụng phiên bản có hiệu lực tại thời điểm đặt hàng.",
        ],
      },
      {
        heading: "9. Luật áp dụng và giải quyết tranh chấp",
        paragraphs: [
          "Điều khoản này được điều chỉnh bởi pháp luật Việt Nam. Tranh chấp được ưu tiên giải quyết bằng thương lượng theo Chính sách giải quyết khiếu nại; nếu không thành, các bên có thể hòa giải, yêu cầu trọng tài thương mại hoặc khởi kiện tại Tòa án có thẩm quyền.",
        ],
      },
      { heading: "10. Liên hệ", bullets: contactBulletsVi() },
    ],
  }),

  ordering: () => ({
    title: "Chính sách đặt hàng",
    summary: "Các bước đặt hàng, xác nhận và hủy đơn trên website Nacoms.",
    sections: [
      {
        heading: "1. Quy trình đặt hàng",
        steps: [
          "Chọn sản phẩm và số lượng, thêm vào giỏ hàng. Khách mua số lượng lớn có thể gửi yêu cầu báo giá (RFQ) và đặt hàng từ báo giá đã chấp nhận.",
          "Đăng nhập tài khoản. Việc đặt hàng bắt buộc phải đăng nhập.",
          "Kiểm tra giỏ hàng, chọn địa chỉ giao hàng và phương thức thanh toán. Giá hàng, thuế, phí vận chuyển và tổng tiền được hiển thị đầy đủ.",
          "Đọc và đồng ý với Điều khoản sử dụng và các chính sách, sau đó xác nhận đặt hàng. Đơn hàng ở trạng thái “Chờ xác nhận”.",
          "Nacoms kiểm tra đơn (sản phẩm, số lượng, giá, địa chỉ, phương thức thanh toán) và xác nhận đơn hàng. Bạn nhận thông báo trong mục Thông báo và có thể theo dõi tại trang Đơn hàng.",
          "Nacoms giao hàng và bạn thanh toán theo phương thức đã chọn.",
        ],
      },
      {
        heading: "2. Đơn hàng của công ty khách hàng",
        bullets: [
          "Đơn đặt nhân danh công ty có thể cần người phê duyệt của chính công ty khách hàng duyệt trước khi chuyển tới Nacoms, tùy cấu hình của công ty.",
          "Đơn thanh toán bằng công nợ cần Nacoms thẩm định hạn mức tín dụng của công ty khách hàng trước khi xác nhận.",
        ],
      },
      {
        heading: "3. Hủy đơn hàng",
        bullets: [
          "Bạn có thể tự hủy đơn hàng trên trang Đơn hàng khi đơn chưa được Nacoms xác nhận.",
          "Sau khi đơn đã được xác nhận, vui lòng liên hệ Bộ phận Chăm sóc khách hàng để được hỗ trợ.",
          "Nacoms có thể từ chối hoặc hủy đơn khi sản phẩm hết hàng, thông tin đơn hàng có sai sót rõ ràng hoặc không thể xác minh thông tin người mua. Nacoms thông báo cho bạn và hoàn lại khoản đã thanh toán (nếu có) theo Chính sách đổi trả và hoàn tiền.",
        ],
      },
      { heading: "4. Hỗ trợ đặt hàng", bullets: contactBulletsVi() },
    ],
  }),

  payment: () => ({
    title: "Chính sách thanh toán",
    summary: "Các phương thức thanh toán Nacoms chấp nhận và lưu ý an toàn khi thanh toán.",
    sections: [
      {
        heading: "1. Chuyển khoản ngân hàng trước khi giao hàng",
        paragraphs: [
          "Bạn chuyển khoản toàn bộ giá trị đơn hàng sau khi Nacoms xác nhận đơn; Nacoms giao hàng sau khi nhận được thanh toán.",
          bankTransferVi(),
        ],
      },
      {
        heading: "2. Thanh toán khi nhận hàng (COD)",
        paragraphs: ["Bạn thanh toán giá trị đơn hàng cho người giao hàng khi nhận hàng."],
      },
      {
        heading: "3. Công nợ cho công ty khách hàng (B2B)",
        bullets: [
          "Chỉ áp dụng cho công ty khách hàng có hạn mức công nợ đã được Nacoms duyệt.",
          "Thời hạn thanh toán 15, 30 hoặc 60 ngày theo điều kiện đã được Nacoms duyệt cho công ty.",
          "Đơn hàng công nợ được Nacoms thẩm định hạn mức trước khi xác nhận.",
        ],
      },
      {
        heading: "4. Hóa đơn",
        paragraphs: [
          "Nacoms xuất hóa đơn điện tử theo thông tin xuất hóa đơn (tên công ty, mã số thuế, địa chỉ) bạn cung cấp. Vui lòng kiểm tra các thông tin này trước khi đặt hàng.",
        ],
      },
      {
        heading: "5. An toàn thanh toán",
        bullets: [
          "Website không thu thập và không lưu thông tin thẻ ngân hàng.",
          "Nacoms không bao giờ yêu cầu bạn cung cấp mật khẩu, mã OTP hoặc thông tin đăng nhập ngân hàng.",
          "Chỉ chuyển khoản vào tài khoản được công bố trên trang này hoặc ghi trong xác nhận đơn hàng của Nacoms. Khi nghi ngờ, hãy gọi hotline để xác minh trước khi chuyển tiền.",
        ],
      },
      {
        heading: "6. Hoàn tiền",
        paragraphs: ["Việc hoàn tiền thực hiện theo Chính sách đổi trả và hoàn tiền."],
      },
    ],
  }),

  shipping: () => ({
    title: "Chính sách vận chuyển và giao nhận",
    summary: "Phí vận chuyển, giao nhận và kiểm tra hàng khi nhận.",
    sections: [
      {
        heading: "1. Phí vận chuyển",
        bullets: [
          "Phí vận chuyển tính theo vùng giao hàng: khu vực Đồng bằng sông Cửu Long áp dụng một mức phí, các tỉnh, thành phố khác áp dụng một mức phí khác.",
          "Đơn hàng đạt ngưỡng giá trị theo quy định được miễn phí vận chuyển.",
          "Mức phí chính xác và ngưỡng miễn phí được hiển thị ở bước đặt hàng theo địa chỉ giao hàng của bạn. Phí vận chuyển và tổng tiền luôn được hiển thị trước khi bạn xác nhận đặt hàng.",
        ],
      },
      {
        heading: "2. Giao hàng",
        bullets: [
          "Nacoms giao hàng đến địa chỉ bạn chọn khi đặt hàng, trực tiếp hoặc qua đơn vị vận chuyển.",
          "Thời gian giao hàng dự kiến được thông báo khi Nacoms xác nhận đơn hàng và có thể thay đổi theo địa chỉ giao hàng.",
          "Nacoms chỉ cung cấp cho đơn vị vận chuyển thông tin cần thiết để giao hàng (tên người nhận, số điện thoại, địa chỉ).",
        ],
      },
      {
        heading: "3. Kiểm tra khi nhận hàng",
        bullets: [
          "Vui lòng kiểm tra tình trạng bao bì, sản phẩm và số lượng khi nhận hàng.",
          "Nếu hàng bị hư hỏng, sai sản phẩm hoặc thiếu số lượng, hãy chụp ảnh hoặc quay video và báo cho Nacoms trong vòng 7 ngày kể từ khi nhận hàng để được xử lý theo Chính sách đổi trả và hoàn tiền.",
        ],
      },
      { heading: "4. Liên hệ về giao hàng", bullets: contactBulletsVi() },
    ],
  }),

  returns: () => ({
    title: "Chính sách đổi trả và hoàn tiền",
    summary: "Điều kiện, thời hạn và cách thức đổi hàng, trả hàng và hoàn tiền.",
    sections: [
      {
        heading: "1. Thời hạn",
        paragraphs: ["Trong vòng 7 ngày kể từ ngày nhận hàng."],
      },
      {
        heading: "2. Trường hợp được đổi hàng hoặc hoàn tiền",
        bullets: [
          "Sản phẩm bị lỗi hoặc hư hỏng.",
          "Sản phẩm đã hết hạn sử dụng.",
          "Giao sai sản phẩm hoặc sai số lượng so với đơn hàng.",
        ],
      },
      {
        heading: "3. Trường hợp không áp dụng",
        bullets: [
          "Đổi trả vì lý do đổi ý đối với hàng thực phẩm đã mở bao bì.",
          "Yêu cầu gửi sau thời hạn 7 ngày kể từ ngày nhận hàng.",
        ],
      },
      {
        heading: "4. Cách gửi yêu cầu",
        steps: [
          "Liên hệ Bộ phận Chăm sóc khách hàng qua e-mail hoặc hotline, cung cấp mã đơn hàng, mô tả vấn đề và hình ảnh hoặc video sản phẩm, bao bì, hạn sử dụng.",
          "Nacoms xác minh yêu cầu và hướng dẫn cách gửi trả hoặc thu hồi hàng (nếu cần).",
          "Nacoms đổi sản phẩm hoặc hoàn tiền theo lựa chọn đã thống nhất với bạn.",
        ],
      },
      {
        heading: "5. Hình thức hoàn tiền",
        bullets: [
          "Hoàn tiền bằng chuyển khoản vào tài khoản ngân hàng do bạn cung cấp.",
          "Với công ty khách hàng mua theo hình thức công nợ, khoản hoàn được trừ vào công nợ.",
          "Nacoms thông báo kết quả xử lý và thời điểm hoàn tiền cho bạn.",
        ],
      },
      { heading: "6. Liên hệ", bullets: contactBulletsVi() },
    ],
  }),

  defects: () => ({
    title: "Chính sách xử lý hàng lỗi",
    summary:
      "Sản phẩm thực phẩm không áp dụng chế độ bảo hành. Chính sách này quy định cách Nacoms xử lý hàng lỗi.",
    sections: [
      {
        heading: "1. Phạm vi",
        paragraphs: [
          "Trái cây sấy và thực phẩm do Nacoms cung cấp không có chế độ bảo hành. Thay vào đó, Nacoms đổi sản phẩm hoặc hoàn tiền đối với hàng lỗi được báo trong vòng 7 ngày kể từ ngày nhận hàng.",
        ],
      },
      {
        heading: "2. Hàng lỗi gồm",
        bullets: [
          "Bao bì bị rách, thủng, hở hoặc phồng khi nhận hàng.",
          "Sản phẩm có dấu hiệu hư hỏng như nấm mốc, biến màu, mùi vị bất thường, có dị vật.",
          "Sản phẩm đã hết hạn sử dụng khi nhận hàng.",
          "Hư hỏng phát sinh trong quá trình vận chuyển.",
          "Giao sai sản phẩm hoặc sai số lượng.",
        ],
      },
      {
        heading: "3. Cách xử lý",
        steps: [
          "Ngừng sử dụng sản phẩm, giữ lại bao bì và sản phẩm.",
          "Báo cho Bộ phận Chăm sóc khách hàng kèm mã đơn hàng, hình ảnh hoặc video và thông tin trên bao bì (lô sản xuất, hạn sử dụng).",
          "Nacoms xác minh và đổi sản phẩm mới hoặc hoàn tiền theo Chính sách đổi trả và hoàn tiền.",
        ],
      },
      {
        heading: "4. Bảo quản",
        paragraphs: [
          "Vui lòng bảo quản sản phẩm theo hướng dẫn trên bao bì. Nếu nghi ngờ sản phẩm có vấn đề về an toàn thực phẩm, hãy ngừng sử dụng và báo ngay cho Nacoms qua hotline.",
        ],
      },
      { heading: "5. Liên hệ", bullets: contactBulletsVi() },
    ],
  }),

  complaints: () => ({
    title: "Chính sách giải quyết khiếu nại",
    summary: "Đầu mối tiếp nhận và quy trình giải quyết khiếu nại, tranh chấp.",
    sections: [
      {
        heading: "1. Đầu mối tiếp nhận khiếu nại",
        bullets: contactBulletsVi(),
      },
      {
        heading: "2. Quy trình giải quyết",
        steps: [
          "Gửi khiếu nại qua e-mail hoặc hotline, nêu họ tên, thông tin liên hệ, mã đơn hàng (nếu có), nội dung khiếu nại và tài liệu, hình ảnh kèm theo.",
          "Nacoms tiếp nhận, xác nhận đã nhận khiếu nại và thông báo thời hạn xử lý dự kiến.",
          "Nacoms xác minh nội dung; có thể đề nghị bạn bổ sung thông tin.",
          "Nacoms thông báo kết quả và phương án giải quyết; thực hiện phương án đã thống nhất.",
        ],
      },
      {
        heading: "3. Khi chưa đồng ý với kết quả",
        paragraphs: [
          "Các bên ưu tiên thương lượng, hòa giải. Nếu không đạt được thỏa thuận, bạn có quyền yêu cầu cơ quan quản lý nhà nước về bảo vệ quyền lợi người tiêu dùng hỗ trợ, hoặc giải quyết tranh chấp tại trọng tài thương mại hay Tòa án có thẩm quyền theo quy định của pháp luật.",
        ],
      },
      {
        heading: "4. Cam kết",
        bullets: [
          "Nacoms tôn trọng và thực hiện pháp luật về bảo vệ quyền lợi người tiêu dùng.",
          "Thông tin bạn cung cấp khi khiếu nại chỉ được dùng để giải quyết khiếu nại.",
          "Nacoms hợp tác với cơ quan nhà nước có thẩm quyền khi được yêu cầu.",
        ],
      },
    ],
  }),

  privacy: () => ({
    title: "Chính sách bảo mật và bảo vệ dữ liệu cá nhân",
    summary:
      "Dữ liệu cá nhân Nacoms thu thập, mục đích, bên nhận, thời gian lưu trữ và quyền của bạn đối với dữ liệu cá nhân.",
    sections: [
      {
        heading: "1. Bên kiểm soát và xử lý dữ liệu",
        paragraphs: [`${merchantLineVi()} Liên hệ về dữ liệu cá nhân: ${m.email}, hotline ${m.hotline}.`],
      },
      {
        heading: "2. Dữ liệu được thu thập",
        bullets: [
          "Tài khoản và hồ sơ: họ tên, e-mail, số điện thoại.",
          "Thông tin công ty: tên công ty, mã số thuế, địa chỉ xuất hóa đơn.",
          "Địa chỉ giao hàng.",
          "Lịch sử đơn hàng, yêu cầu báo giá và giỏ hàng.",
          "E-mail đăng ký nhận bản tin (chỉ khi bạn đồng ý).",
          "Thông tin trong đề nghị hợp tác: tên công ty, người liên hệ, e-mail, số điện thoại, nội dung.",
          "Cookie phiên đăng nhập và dữ liệu lưu trên trình duyệt (ngôn ngữ, giao diện, giỏ hàng khi chưa đăng nhập) cần thiết để website hoạt động. Website không dùng cookie quảng cáo.",
        ],
        paragraphs: ["Nacoms không thu thập dữ liệu cá nhân nhạy cảm và không lưu thông tin thẻ ngân hàng."],
      },
      {
        heading: "3. Mục đích xử lý",
        bullets: [
          "Xử lý đơn hàng và yêu cầu báo giá.",
          "Giao hàng.",
          "Xuất hóa đơn và thực hiện nghĩa vụ kế toán, thuế.",
          "Chăm sóc khách hàng, giải quyết đổi trả và khiếu nại.",
          "Gửi bản tin, thông tin sản phẩm và khuyến mãi — chỉ khi bạn đồng ý.",
        ],
      },
      {
        heading: "4. Cơ sở xử lý",
        bullets: [
          "Thực hiện hợp đồng mua bán với bạn (đơn hàng, giao hàng, chăm sóc khách hàng).",
          "Nghĩa vụ kế toán, thuế theo quy định của pháp luật (hóa đơn, chứng từ).",
          "Sự đồng ý của bạn đối với bản tin; bạn có thể rút lại sự đồng ý bất cứ lúc nào.",
        ],
      },
      {
        heading: "5. Bên nhận dữ liệu",
        paragraphs: ["Nacoms chỉ chia sẻ dữ liệu cần thiết cho mục đích tương ứng với:"],
        bullets: [
          "Đơn vị vận chuyển — để giao hàng.",
          "Ngân hàng, cổng thanh toán — để thanh toán và hoàn tiền.",
          "Phần mềm kế toán và hóa đơn điện tử MISA — để xuất hóa đơn, ghi sổ kế toán.",
          "Nhà cung cấp hạ tầng máy chủ, e-mail (Cloudflare) — để vận hành website và gửi e-mail.",
          "Cơ quan nhà nước có thẩm quyền — khi pháp luật yêu cầu.",
        ],
      },
      {
        heading: "6. Thời gian lưu trữ",
        bullets: [
          "Chứng từ đơn hàng, hóa đơn: 10 năm theo quy định về kế toán.",
          "Thông báo trong ứng dụng: xóa sau 365 ngày.",
          "Giỏ hàng không sử dụng: xóa sau 180 ngày.",
          "E-mail nhận bản tin: đến khi bạn hủy nhận tin; khi hủy, e-mail được xóa khỏi danh sách.",
          "Thông tin tài khoản: trong thời gian bạn sử dụng tài khoản, trừ dữ liệu phải lưu theo quy định nêu trên.",
        ],
      },
      {
        heading: "7. Quyền của bạn và cách thực hiện",
        bullets: [
          "Quyền được biết, truy cập và nhận bản sao dữ liệu: dùng nút “Tải dữ liệu của tôi” tại trang Hồ sơ.",
          "Quyền chỉnh sửa: cập nhật tại trang Hồ sơ hoặc gửi yêu cầu qua e-mail.",
          `Quyền yêu cầu xóa, hạn chế xử lý, phản đối xử lý hoặc rút lại sự đồng ý: gửi yêu cầu tới ${m.email} hoặc gọi hotline ${m.hotline}. Dữ liệu phải lưu theo quy định về kế toán, thuế không thể xóa trước thời hạn.`,
          "Hủy nhận bản tin bất cứ lúc nào tại trang Hủy nhận tin.",
          "Quyền khiếu nại, tố cáo, khởi kiện và yêu cầu bồi thường theo quy định của pháp luật.",
        ],
      },
      {
        heading: "8. Bảo vệ dữ liệu",
        paragraphs: [
          "Dữ liệu được truyền qua kết nối mã hóa (HTTPS), truy cập được phân quyền theo nhu cầu công việc, và tài khoản có thể bật đăng nhập hai bước. Không biện pháp nào an toàn tuyệt đối: rủi ro như truy cập trái phép hoặc rò rỉ dữ liệu vẫn có thể xảy ra. Khi phát hiện sự cố, Nacoms xử lý và thông báo theo quy định của pháp luật về bảo vệ dữ liệu cá nhân.",
        ],
      },
      {
        heading: "9. Thay đổi chính sách",
        paragraphs: [
          "Bản cập nhật được công bố trên trang này kèm phiên bản và ngày hiệu lực. Với thay đổi về mục đích xử lý dựa trên sự đồng ý, Nacoms sẽ xin lại sự đồng ý của bạn.",
        ],
      },
    ],
  }),
};

const en: Record<LegalPageId, () => LegalDocument> = {
  terms: () => ({
    title: "Terms of use",
    summary: "Conditions for using the Nacoms web shop and app, for every visitor and buyer.",
    sections: [
      {
        heading: "1. Owner of the website",
        paragraphs: [
          `The Nacoms web shop and buying app are owned and operated by ${merchantLineEn()} Legal representative: ${m.legalRepresentative}.`,
          "By visiting or using the website, or placing an order, you accept these Terms of use and the ordering, payment, shipping, returns and refunds, defective goods, complaints and privacy policies published on the website.",
        ],
      },
      {
        heading: "2. Accounts",
        bullets: [
          "You must sign in to place orders, request quotes and track orders.",
          "You keep your sign-in details secret and are responsible for what is done with your account. Tell Nacoms at once if you suspect unauthorised access.",
          "A person buying for a company may order on its behalf only when the company has invited them and granted the permission. The customer company is responsible for the permissions it grants.",
          "The details you give (name, phone, company name, tax code, addresses) must be accurate and kept up to date.",
        ],
      },
      {
        heading: "3. Product information and prices",
        bullets: [
          "Nacoms describes products (ingredients, pack size, weight, shelf life, storage) truthfully, as on the product label. Photos are illustrative; dried fruit made from natural produce can vary slightly in colour and shape between batches.",
          "Prices are in Vietnamese dong. Wholesale prices may depend on your customer tier or on an accepted quote.",
          "The goods price, VAT, shipping fee and total amount are shown before you confirm an order.",
        ],
      },
      {
        heading: "4. Orders and the contract",
        paragraphs: [
          "An order you send is an offer to buy. The sales contract is formed when Nacoms confirms the order. The steps are described in the Ordering policy.",
        ],
      },
      {
        heading: "5. Prohibited use",
        bullets: [
          "Using the website for unlawful purposes, fraud or impersonation.",
          "Interfering with, probing or disrupting the system, or accessing data you are not entitled to.",
          "Collecting data from the website with automated tools without Nacoms' written consent.",
          "Placing orders or quote requests without a genuine intention to buy.",
        ],
      },
      {
        heading: "6. Intellectual property",
        paragraphs: [
          "The trade name, trademarks, images, articles and other content on the website belong to Nacoms or its licensors and may not be copied or used commercially without Nacoms' consent.",
        ],
      },
      {
        heading: "7. Responsibility",
        paragraphs: [
          "Nacoms works to keep the website available and accurate, but it may be interrupted for maintenance or by force majeure. These terms do not exclude or limit consumer rights under Vietnamese consumer protection law.",
        ],
      },
      {
        heading: "8. Changes",
        paragraphs: [
          "Nacoms may update these terms and policies. Each update is published on the website with its version and effective date. An order is governed by the version in force when it was placed.",
        ],
      },
      {
        heading: "9. Governing law and disputes",
        paragraphs: [
          "These terms are governed by the law of Vietnam. Disputes are first settled by negotiation under the Complaints policy; failing that, the parties may use mediation, commercial arbitration or a competent court.",
        ],
      },
      { heading: "10. Contact", bullets: contactBulletsEn() },
    ],
  }),

  ordering: () => ({
    title: "Ordering policy",
    summary: "How to order, how orders are confirmed and how to cancel.",
    sections: [
      {
        heading: "1. Ordering steps",
        steps: [
          "Choose products and quantities and add them to the cart. Volume buyers can send a request for quotation (RFQ) and order from an accepted quote.",
          "Sign in. Placing an order requires an account.",
          "Review the cart, choose the delivery address and payment method. Goods price, tax, shipping fee and total are shown in full.",
          "Read and accept the Terms of use and policies, then confirm the order. The order is “Awaiting confirmation”.",
          "Nacoms checks the order (products, quantities, price, address, payment method) and confirms it. You are notified under Notifications and can follow the order on the Orders page.",
          "Nacoms delivers and you pay with the method you chose.",
        ],
      },
      {
        heading: "2. Orders by customer companies",
        bullets: [
          "An order placed for a company may need approval by an approver of that customer company before it reaches Nacoms, depending on the company's settings.",
          "An order paid on credit terms needs Nacoms' credit review of the customer company before confirmation.",
        ],
      },
      {
        heading: "3. Cancelling an order",
        bullets: [
          "You can cancel an order yourself on the Orders page until Nacoms confirms it.",
          "After confirmation, please contact Customer Care for help.",
          "Nacoms may decline or cancel an order when a product is out of stock, the order contains an obvious error, or the buyer's details cannot be verified. Nacoms informs you and refunds any amount paid under the Returns and refunds policy.",
        ],
      },
      { heading: "4. Ordering help", bullets: contactBulletsEn() },
    ],
  }),

  payment: () => ({
    title: "Payment policy",
    summary: "Payment methods Nacoms accepts and how to pay safely.",
    sections: [
      {
        heading: "1. Bank transfer before delivery",
        paragraphs: [
          "You transfer the full order amount after Nacoms confirms the order; Nacoms ships once the payment is received.",
          bankTransferEn(),
        ],
      },
      {
        heading: "2. Cash on delivery (COD)",
        paragraphs: ["You pay the order amount to the courier when you receive the goods."],
      },
      {
        heading: "3. Credit terms for customer companies (B2B)",
        bullets: [
          "Only for customer companies with a credit limit approved by Nacoms.",
          "Payment within 15, 30 or 60 days, as approved by Nacoms for the company.",
          "Credit orders are checked against the credit limit by Nacoms before confirmation.",
        ],
      },
      {
        heading: "4. Invoices",
        paragraphs: [
          "Nacoms issues an electronic VAT invoice with the billing details (company name, tax code, address) you provide. Please check them before ordering.",
        ],
      },
      {
        heading: "5. Paying safely",
        bullets: [
          "The website does not collect or store bank card details.",
          "Nacoms never asks for your banking password, OTP or sign-in details.",
          "Only transfer to the account published on this page or stated in Nacoms' order confirmation. If in doubt, call the hotline before paying.",
        ],
      },
      {
        heading: "6. Refunds",
        paragraphs: ["Refunds follow the Returns and refunds policy."],
      },
    ],
  }),

  shipping: () => ({
    title: "Shipping and delivery policy",
    summary: "Shipping fees, delivery and checking goods on receipt.",
    sections: [
      {
        heading: "1. Shipping fees",
        bullets: [
          "Fees depend on the delivery region: one rate for the Mekong Delta region and another rate for other provinces and cities.",
          "Orders that reach the free-shipping threshold ship free of charge.",
          "The exact fee and threshold for your delivery address are shown at checkout. The shipping fee and total are always shown before you confirm an order.",
        ],
      },
      {
        heading: "2. Delivery",
        bullets: [
          "Nacoms delivers to the address you choose when ordering, itself or through a courier.",
          "The expected delivery time is given when Nacoms confirms the order and may vary with the delivery address.",
          "Nacoms gives the courier only what it needs to deliver (recipient name, phone number, address).",
        ],
      },
      {
        heading: "3. Checking goods on receipt",
        bullets: [
          "Please check the packaging, products and quantities when you receive the goods.",
          "If goods are damaged, wrong or short, take photos or a video and tell Nacoms within 7 days of receipt so it can be handled under the Returns and refunds policy.",
        ],
      },
      { heading: "4. Delivery contact", bullets: contactBulletsEn() },
    ],
  }),

  returns: () => ({
    title: "Returns and refunds policy",
    summary: "When and how to exchange or return goods and get a refund.",
    sections: [
      { heading: "1. Time limit", paragraphs: ["Within 7 days of receiving the goods."] },
      {
        heading: "2. Eligible cases",
        bullets: [
          "The product is defective or damaged.",
          "The product is past its expiry date.",
          "The wrong product or wrong quantity was delivered.",
        ],
      },
      {
        heading: "3. Not eligible",
        bullets: [
          "Change-of-mind returns of food products whose packaging has been opened.",
          "Requests made more than 7 days after receipt.",
        ],
      },
      {
        heading: "4. How to request",
        steps: [
          "Contact Customer Care by e-mail or hotline with the order code, a description, and photos or a video of the product, packaging and expiry date.",
          "Nacoms verifies the request and explains how to return the goods or arranges collection (if needed).",
          "Nacoms exchanges the product or refunds you, as agreed with you.",
        ],
      },
      {
        heading: "5. How refunds are paid",
        bullets: [
          "By bank transfer to the account you provide.",
          "For customer companies buying on credit terms, the refund is deducted from the amount owed.",
          "Nacoms tells you the outcome and when the refund will be made.",
        ],
      },
      { heading: "6. Contact", bullets: contactBulletsEn() },
    ],
  }),

  defects: () => ({
    title: "Defective goods policy",
    summary: "Food products carry no warranty. This policy explains how Nacoms handles defective goods.",
    sections: [
      {
        heading: "1. Scope",
        paragraphs: [
          "Dried fruit and other food products supplied by Nacoms carry no warranty. Instead, Nacoms replaces or refunds defective goods reported within 7 days of receipt.",
        ],
      },
      {
        heading: "2. Defective goods include",
        bullets: [
          "Packaging torn, punctured, open or swollen on receipt.",
          "Signs of spoilage such as mould, discolouration, unusual smell or taste, or foreign objects.",
          "Products past their expiry date on receipt.",
          "Damage during transport.",
          "Wrong product or wrong quantity.",
        ],
      },
      {
        heading: "3. What to do",
        steps: [
          "Stop using the product and keep the product and packaging.",
          "Tell Customer Care, with the order code, photos or a video and the batch and expiry date on the pack.",
          "Nacoms verifies the report and replaces or refunds the goods under the Returns and refunds policy.",
        ],
      },
      {
        heading: "4. Storage",
        paragraphs: [
          "Please store products as instructed on the packaging. If you suspect a food-safety problem, stop using the product and call the Nacoms hotline at once.",
        ],
      },
      { heading: "5. Contact", bullets: contactBulletsEn() },
    ],
  }),

  complaints: () => ({
    title: "Complaints policy",
    summary: "Who handles complaints and how complaints and disputes are resolved.",
    sections: [
      { heading: "1. Complaints contact", bullets: contactBulletsEn() },
      {
        heading: "2. Process",
        steps: [
          "Send your complaint by e-mail or hotline with your name, contact details, order code (if any), the issue and any documents or photos.",
          "Nacoms acknowledges the complaint and tells you the expected handling time.",
          "Nacoms investigates and may ask you for more information.",
          "Nacoms tells you the outcome and proposed remedy, and carries out the agreed remedy.",
        ],
      },
      {
        heading: "3. If you disagree with the outcome",
        paragraphs: [
          "The parties first try negotiation and mediation. If no agreement is reached, you may ask the state consumer protection authority for assistance, or bring the dispute to commercial arbitration or a competent court as provided by law.",
        ],
      },
      {
        heading: "4. Commitments",
        bullets: [
          "Nacoms respects and complies with consumer protection law.",
          "Information you give in a complaint is used only to resolve it.",
          "Nacoms cooperates with competent authorities when requested.",
        ],
      },
    ],
  }),

  privacy: () => ({
    title: "Privacy and personal data policy",
    summary:
      "What personal data Nacoms collects, why, who receives it, how long it is kept, and your rights.",
    sections: [
      {
        heading: "1. Data controller and processor",
        paragraphs: [`${merchantLineEn()} Personal data contact: ${m.email}, hotline ${m.hotline}.`],
      },
      {
        heading: "2. Data collected",
        bullets: [
          "Account and profile: name, e-mail, phone number.",
          "Company details: company name, tax code, billing address.",
          "Delivery addresses.",
          "Order, quote request and cart history.",
          "E-mail for the newsletter (only with your consent).",
          "Partnership enquiries: company name, contact person, e-mail, phone, message.",
          "A sign-in session cookie and browser storage (language, theme, cart before sign-in) that the website needs to work. The website uses no advertising cookies.",
        ],
        paragraphs: ["Nacoms does not collect sensitive personal data and does not store bank card details."],
      },
      {
        heading: "3. Purposes",
        bullets: [
          "Processing orders and quote requests.",
          "Delivery.",
          "Invoicing and accounting and tax obligations.",
          "Customer care, returns and complaints.",
          "Newsletters, product news and offers — only with your consent.",
        ],
      },
      {
        heading: "4. Legal basis",
        bullets: [
          "Performance of the sales contract with you (orders, delivery, customer care).",
          "Accounting and tax obligations under the law (invoices, records).",
          "Your consent for the newsletter, which you can withdraw at any time.",
        ],
      },
      {
        heading: "5. Recipients",
        paragraphs: ["Nacoms shares only the data needed for each purpose with:"],
        bullets: [
          "Couriers — for delivery.",
          "Banks and payment gateways — for payments and refunds.",
          "MISA accounting and e-invoicing software — for invoices and bookkeeping.",
          "Server and e-mail infrastructure providers (Cloudflare) — to run the website and send e-mail.",
          "Competent authorities — when the law requires.",
        ],
      },
      {
        heading: "6. Retention",
        bullets: [
          "Order records and invoices: 10 years, as accounting law requires.",
          "In-app notifications: deleted after 365 days.",
          "Unused carts: deleted after 180 days.",
          "Newsletter e-mail: until you unsubscribe; unsubscribing deletes it from the list.",
          "Account details: while you use the account, except the records that must be kept as above.",
        ],
      },
      {
        heading: "7. Your rights and how to use them",
        bullets: [
          "Right to be informed, to access and to receive a copy: use “Download my data” on your Profile page.",
          "Right to rectification: update your Profile or e-mail us.",
          `Right to erasure, restriction, objection or withdrawal of consent: write to ${m.email} or call ${m.hotline}. Records that accounting and tax law requires Nacoms to keep cannot be erased early.`,
          "Unsubscribe from the newsletter at any time on the Unsubscribe page.",
          "Right to complain, to bring a claim and to seek compensation as provided by law.",
        ],
      },
      {
        heading: "8. Security",
        paragraphs: [
          "Data travels over encrypted connections (HTTPS), access is limited to people who need it, and accounts can use two-step sign-in. No measure is perfectly secure: risks such as unauthorised access or data leaks remain. If an incident occurs, Nacoms handles it and gives notice as personal data protection law requires.",
        ],
      },
      {
        heading: "9. Changes",
        paragraphs: [
          "Updates are published on this page with their version and effective date. For a new purpose that relies on consent, Nacoms will ask for your consent again.",
        ],
      },
    ],
  }),
};

export function legalDocument(id: LegalPageId, locale: LegalLocale): LegalDocument {
  return (locale === "en" ? en : vi)[id]();
}

/** The i18n service uses "vi-VN", "en" and "en-US"; legal texts exist in Vietnamese and English. */
export function legalLocale(locale: string | null | undefined): LegalLocale {
  return (locale ?? "").toLowerCase().startsWith("en") ? "en" : "vi";
}
