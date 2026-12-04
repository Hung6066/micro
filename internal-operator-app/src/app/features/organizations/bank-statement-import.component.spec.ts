import { parseAmount, parseCsv, parseDate, readStatement } from "./bank-statement-import.component";

describe("bank statement CSV", () => {
  it("splits comma, semicolon and quoted cells", () => {
    expect(parseCsv('a,"b, c",d\n1,2,3')).toEqual([["a", "b, c", "d"], ["1", "2", "3"]]);
    expect(parseCsv("a;b;c\r\n1;2;3\r\n")).toEqual([["a", "b", "c"], ["1", "2", "3"]]);
    expect(parseCsv('x,"say ""hi"""')).toEqual([["x", 'say "hi"']]);
  });

  it("reads VND amounts in any grouping and treats a minus as a debit", () => {
    expect(parseAmount("5.000.000")).toBe(5_000_000);
    expect(parseAmount("5,000,000 VND")).toBe(5_000_000);
    expect(parseAmount("-300.000")).toBe(-300_000);
    expect(parseAmount("(300,000)")).toBe(-300_000);
    expect(parseAmount("")).toBeNull();
  });

  it("reads day-first and ISO dates", () => {
    expect(parseDate("31/12/2026")).toBe("2026-12-31T05:00:00.000Z");
    expect(parseDate("01-02-2026 08:30")).toBe("2026-02-01T05:00:00.000Z");
    expect(parseDate("2026-12-31")).toBe("2026-12-31T05:00:00.000Z");
    expect(parseDate("hôm qua")).toBeNull();
  });

  it("finds the header row below bank preamble lines and maps Vietnamese column names", () => {
    const csv = [
      "SAO KÊ TÀI KHOẢN;;;;",
      "Số tài khoản: 0123;;;;",
      "Ngày giao dịch;Số tham chiếu;Ghi nợ;Ghi có;Nội dung",
      "02/12/2026;FT001;;5.000.000;CTY ALPHA TT BH-1A2B3C4D",
      "03/12/2026;FT002;22.000;;Phí dịch vụ",
    ].join("\n");
    const { lines, error } = readStatement(csv);
    expect(error).toBeNull();
    expect(lines.length).toBe(2);
    expect(lines[0]).toEqual({ date: "2026-12-02T05:00:00.000Z", amount: 5_000_000, description: "CTY ALPHA TT BH-1A2B3C4D", reference: "FT001" });
    expect(lines[1].amount).toBe(0);
  });

  it("explains a file without the needed columns", () => {
    expect(readStatement("a,b\n1,2").error).toBe("operator.bank.noHeader");
  });
});
