import { aiErrorMessage, buildAiRequest } from "./ai-assistant.component";

describe("AI assistant (design 18.3)", () => {
  it("builds a request per mode only when it can run", () => {
    expect(buildAiRequest("write", "  orders per day ", null, null)).toEqual({ mode: "write", description: "orders per day" });
    expect(buildAiRequest("write", "   ", "SELECT 1", null)).toBeNull();
    expect(buildAiRequest("explain", "", " SELECT 1 ", null)).toEqual({ mode: "explain", sql: "SELECT 1" });
    expect(buildAiRequest("explain", "", null, null)).toBeNull();
    expect(buildAiRequest("fix", "", "SELECT nme FROM t", null)).toBeNull();
    expect(buildAiRequest("fix", "", "SELECT nme FROM t", { error: "statement_error", message: "no column", sqlstate: "42703", detail: "secret detail" })).toEqual({
      mode: "fix",
      sql: "SELECT nme FROM t",
      sqlstate: "42703",
      message: "no column",
    });
  });

  it("never sends the error detail", () => {
    const request = buildAiRequest("fix", "", "SELECT 1", { error: "e", message: "m", detail: "row data" });
    expect(JSON.stringify(request)).not.toContain("row data");
  });

  it("maps error codes to messages", () => {
    expect(aiErrorMessage(404, "db_access_ai_disabled")[0]).toBe("admin.dbAccessAiDisabled");
    expect(aiErrorMessage(404, undefined)[0]).toBe("admin.dbAccessAiDisabled");
    expect(aiErrorMessage(429, "db_access_ai_rate_limited")[0]).toBe("admin.dbAccessAiRateLimited");
    expect(aiErrorMessage(503, "db_access_ai_normalize_unavailable")[0]).toBe("admin.dbAccessAiNormalizeUnavailable");
    expect(aiErrorMessage(422, "db_access_ai_refused")[0]).toBe("admin.dbAccessAiRefused");
    expect(aiErrorMessage(400, undefined)[0]).toBe("admin.dbAccessAiInvalid");
    expect(aiErrorMessage(502, "db_access_ai_failed")[0]).toBe("admin.dbAccessAiFailed");
  });
});
