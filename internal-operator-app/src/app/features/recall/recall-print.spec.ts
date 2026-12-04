import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { operatorGovernanceTranslations } from "../../core/i18n/operator-governance-translations";
import { operatorPrintTranslations } from "../../core/i18n/operator-print-translations";
import { PrintDocumentComponent } from "../../core/print/print-document.component";
import type { PrintLogResult } from "../../core/print/operator-print.service";
import type { RecallReport } from "./recall-api.service";
import { buildRecallPrintDocument, recallPrintRowCount } from "./recall-print";

/** A recall report as the API returns it (RecallReportDto), for lot FG-2412-01 of finished cashew. */
const RECALL_REPORT_FIXTURE: RecallReport = {
  tenantKey: "nacoms",
  lot: {
    lotId: "lot-fg", sku: "FG-CASHEW-W320", lotCode: "FG-2412-01", lotType: "FinishedGood", disposition: "Quarantined", qualityStatus: "Passed",
    quantityOnHand: 120.5, uom: "kg", manufacturedOn: "2026-11-20", bestBefore: "2027-11-20", receivedAt: null, sourceLotCode: null,
  },
  oneStepBack: {
    producedBy: [{ transformationId: "t1", processStep: "roasting", batchNumber: "BT-77", batchStatus: "Completed", productionOrderNumber: "MO-15", inputQuantity: 200, outputQuantity: 150, occurredAt: "2026-11-20T03:00:00Z" }],
    inputLots: [{ lotId: "lot-rm", sku: "RM-RAW-CASHEW", lotCode: "RM-1101", lotType: "RawMaterial", disposition: "Consumed", quantityUsed: 200, uom: "kg", batchNumber: "BT-77" }],
    supplierReceipts: [{
      lotId: "lot-rm", lotCode: "RM-1101", receiptNumber: "GRN-9", receivedAt: "2026-11-01T02:00:00Z", quantity: 500, acceptedQuantity: 480, uom: "kg",
      supplierLotCode: "SUP-LOT-3", deliveryNoteNumber: "DN-44", supplierCode: "SUP-BP", supplierName: "Binh Phuoc Farm", supplierContactPhone: "0901 000 111",
      purchaseOrderNumber: "PO-31", certificateOfAnalysisReference: "COA-31",
    }],
  },
  oneStepForward: {
    outputLots: [{ lotId: "lot-pk", sku: "FG-CASHEW-BOX", lotCode: "PK-2412-05", lotType: "FinishedGood", disposition: "Released", quantityOnHand: 40, uom: "kg", quantityFromStartingLot: 60, processStep: "packing", batchNumber: "BT-80", producedAt: "2026-11-22T05:00:00Z" }],
    productionBatches: [{ productionBatchId: "b80", batchNumber: "BT-80", status: "Completed", productionOrderNumber: "MO-16", productSku: "FG-CASHEW-BOX", quantityConsumed: 60, outputLotCode: "PK-2412-05", startedAt: "2026-11-22T01:00:00Z", completedAt: "2026-11-22T05:00:00Z" }],
  },
  customerOrders: [{ salesOrderId: "so-1", customerId: "cust-coopmart", orderPlacedAt: "2026-11-25T01:00:00Z", lotId: "lot-pk", lotCode: "PK-2412-05", sku: "FG-CASHEW-BOX", relation: "downstream", quantity: 20, uom: "kg", reservationStatus: "Allocated", reservedAt: "2026-11-25T02:00:00Z" }],
  downstreamImpact: [{ lotId: "lot-pk", sku: "FG-CASHEW-BOX", lotCode: "PK-2412-05", disposition: "Released", quantity: 40, uom: "kg", relation: "output", batchNumber: "BT-80" }],
  totals: { uom: "kg", quantityProduced: 150, quantityConsumedInProduction: 60, quantityInStock: 120.5, quantityAllocated: 20, inputLotCount: 1, outputLotCount: 1, supplierCount: 1, downstreamLotCount: 1, customerOrderCount: 1 },
  generatedAt: "2026-12-04T07:00:00Z",
  generatedBy: "qa.lan",
};

const SHIPMENT: NonNullable<RecallReport["shipments"]>[number] = {
  salesOrderId: "so-1", orderNumber: "A1B2C3D4", customerId: "org-coop", customerName: "Co.opmart <Q1>", shipTo: "12 Lê Lợi, Quận 1",
  shippedAt: "2026-11-28T03:00:00Z", lotId: "lot-pk", lotCode: "PK-2412-05", sku: "FG-CASHEW-BOX", relation: "downstream", quantity: 20, uom: "kg",
};

const LOG: PrintLogResult = {
  auditEventId: "audit-42", list: "recall-report", format: "print", tenantKey: "nacoms", actor: "qa.mai",
  recordedAt: "2026-12-04T07:05:00Z", rowCount: 7, truncated: false,
};

describe("Recall report printout", () => {
  let i18n: HisHopeI18nService;

  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [PrintDocumentComponent] });
    i18n = TestBed.inject(HisHopeI18nService);
    for (const [locale, translations] of Object.entries(operatorGovernanceTranslations)) i18n.registerTranslations(locale, translations);
    for (const [locale, translations] of Object.entries(operatorPrintTranslations)) i18n.registerTranslations(locale, translations);
    i18n.setLocale("vi-VN", false);
  });

  function render(tenantLabel: string | null) {
    const fixture = TestBed.createComponent(PrintDocumentComponent);
    fixture.componentInstance.document = buildRecallPrintDocument(i18n, RECALL_REPORT_FIXTURE, LOG, tenantLabel);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  function field(element: HTMLElement, label: string): string | undefined {
    const row = [...element.querySelectorAll(".op-print-doc__fields div")].find((div) => div.querySelector("dt")?.textContent?.trim() === label);
    return row?.querySelector("dd")?.textContent?.trim();
  }

  it("heads the document with the company, lot, product, generation time and who printed it", () => {
    const element = render("Nacoms Food");

    expect(element.querySelector("h1")!.textContent).toContain("Báo cáo truy xuất thu hồi lô");
    expect(field(element, "Công ty")).toBe("Nacoms Food");
    expect(field(element, "Lô")).toBe("FG-2412-01");
    expect(field(element, "Sản phẩm (SKU)")).toBe("FG-CASHEW-W320");
    expect(field(element, "Tình trạng")).toBe("Quarantined");
    expect(field(element, "Người lập báo cáo")).toBe("qa.lan");
    expect(field(element, "Báo cáo lập lúc")).toBe(i18n.formatDateTime("2026-12-04T07:00:00Z"));
    expect(field(element, "Người in")).toBe("qa.mai");
    expect(field(element, "Thời điểm in")).toBe(i18n.formatDateTime("2026-12-04T07:05:00Z"));
    expect(field(element, "Ngày nhận")).withContext("empty fields are left out").toBeUndefined();
  });

  it("falls back to the tenant key when the tenant has no display name", () => {
    expect(field(render(null), "Công ty")).toBe("nacoms");
  });

  it("prints the backward and forward trace as tables with headers", () => {
    const element = render("Nacoms Food");
    const sections = [...element.querySelectorAll(".op-print-doc__section")];
    const titles = sections.map((section) => section.querySelector("h2")!.textContent!.trim());

    expect(titles).toEqual([
      "Tổng hợp",
      "Một bước trước: quá trình tạo ra lô",
      "Một bước trước: lô nguyên liệu đầu vào",
      "Một bước trước: nhà cung cấp và phiếu nhập",
      "Một bước sau: lô thành phẩm/bán thành phẩm",
      "Một bước sau: mẻ đã dùng lô",
      "Đơn hàng và khách hàng",
      "Đã giao cho khách hàng",
      "Toàn bộ lô hạ nguồn bị ảnh hưởng",
    ]);
    // The fixture has no shipments: that section shows its empty text instead of a table.
    for (const section of sections.filter((_, index) => index !== 7)) expect(section.querySelector("table thead th")).withContext("repeated header row").not.toBeNull();

    const suppliers = sections[3].textContent!;
    expect(suppliers).toContain("Binh Phuoc Farm (SUP-BP)");
    expect(suppliers).toContain("PO-31");
    expect(suppliers).toContain("SUP-LOT-3");

    const outputRow = [...sections[4].querySelectorAll("tbody td")].map((td) => td.textContent!.trim());
    expect(outputRow[0]).toBe("PK-2412-05");
    expect(outputRow).toContain(`${i18n.formatNumber(40, { maximumFractionDigits: 3 })} kg`);
    expect(outputRow).toContain("Released");
    expect(sections[6].textContent).toContain("cust-coopmart");
  });

  it("ends with blank signature lines and the audit reference", () => {
    const element = render("Nacoms Food");
    const signatures = element.querySelectorAll(".op-print-doc__signature");
    expect(signatures.length).toBe(2);
    expect(signatures[0].textContent).toContain("Người lập");
    expect(signatures[1].textContent).toContain("Người kiểm tra và phê duyệt (QA)");
    expect(signatures[0].querySelectorAll(".op-print-doc__line").length).toBe(2);
    expect(element.querySelector(".op-print-doc__footer")!.textContent).toContain("audit-42");
  });

  it("shows the empty text for a section without rows", () => {
    const report: RecallReport = { ...RECALL_REPORT_FIXTURE, customerOrders: [] };
    const fixture = TestBed.createComponent(PrintDocumentComponent);
    fixture.componentInstance.document = buildRecallPrintDocument(i18n, report, LOG, "Nacoms Food");
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain("Chưa có đơn khách hàng nào nhận hàng từ lô này.");
  });

  it("counts every printed trace row for the print log", () => {
    expect(recallPrintRowCount(RECALL_REPORT_FIXTURE)).toBe(7);
    expect(recallPrintRowCount({ ...RECALL_REPORT_FIXTURE, shipments: [SHIPMENT] })).toBe(8);
  });

  it("prints what was shipped to each customer and the shipped totals (plan 2.3)", () => {
    const report: RecallReport = {
      ...RECALL_REPORT_FIXTURE,
      shipments: [SHIPMENT],
      totals: { ...RECALL_REPORT_FIXTURE.totals, quantityShipped: 0, shippedOrderCount: 1, shippedCustomerCount: 1 },
    };
    const fixture = TestBed.createComponent(PrintDocumentComponent);
    fixture.componentInstance.document = buildRecallPrintDocument(i18n, report, LOG, "Nacoms Food");
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const sections = [...element.querySelectorAll(".op-print-doc__section")];
    const shipped = sections.find((section) => section.querySelector("h2")!.textContent!.trim() === "Đã giao cho khách hàng")!;
    const cells = [...shipped.querySelectorAll("tbody td")].map((td) => td.textContent!.trim());
    expect(cells).toContain("Co.opmart <Q1> (org-coop)");
    expect(cells).toContain("A1B2C3D4");
    expect(cells).toContain("12 Lê Lợi, Quận 1");
    expect(cells).toContain("Lô phía sau");
    expect(cells).toContain(`${i18n.formatNumber(20, { maximumFractionDigits: 3 })} kg`);
    expect(shipped.innerHTML).withContext("text is escaped by the template").not.toContain("<Q1>");
    const totals = [...sections[0].querySelectorAll("thead th")].map((th) => th.textContent!.trim());
    expect(totals).toContain("Số lượng đã giao");
    expect(totals).toContain("Khách hàng đã nhận");
  });

  it("prints the empty shipped section for reports from before the field existed", () => {
    const element = render("Nacoms Food");
    expect(element.textContent).toContain("Chưa có hàng nào từ lô này được giao cho khách hàng.");
    expect(element.textContent).not.toContain("undefined");
  });
});
