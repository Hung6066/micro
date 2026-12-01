using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace His.Hope.IdentityService.Application.DbAccess;

/// <summary>
/// AI assistant of the SQL console (design 18.3): write SQL from a description, explain a statement, fix an error.
/// Runs server-side; the browser never sees the API key. Only schema metadata, gateway-normalized SQL (literals as
/// $n) and the error's sqlstate/message are sent, never table data or results.
/// </summary>
public sealed class DbAccessAiOptions
{
    public const string SectionName = "DbAccess:Ai";

    /// <summary>Off until the user stores the Anthropic API key in Vault.</summary>
    public bool Enabled { get; set; }

    /// <summary>File holding the API key (Vault-rendered secret mount); read on each call so a rotation needs no restart.</summary>
    public string ApiKeyFile { get; set; } = "/etc/hishop/secrets/anthropic/api-key";

    public string Model { get; set; } = "claude-opus-5-5";

    public int MaxRequestsPerHour { get; set; } = 30;

    public int MaxTokens { get; set; } = 16000;

    /// <summary>Limits on what is sent: the description and the schema text.</summary>
    public int MaxPromptChars { get; set; } = 4000;

    public int MaxSchemaChars { get; set; } = 120_000;
}

public static class DbAccessAiModes
{
    public const string Write = "write";
    public const string Explain = "explain";
    public const string Fix = "fix";
    public static readonly IReadOnlyList<string> All = [Write, Explain, Fix];
}

/// <summary>What goes to the model (already minimized).</summary>
public sealed record DbAccessAiRequest(
    string Mode, string Instructions, string SchemaBlock, string UserContent, string Effort, int MaxTokens, string Model);

/// <summary>The structured answer (design 18.3: sql, explanation, warnings) plus usage for the audit.</summary>
public sealed record DbAccessAiResult(
    string Sql, string Explanation, IReadOnlyList<string> Warnings, string Model, long InputTokens, long OutputTokens,
    long CacheReadTokens, bool Refused, string? RefusalCategory);

public interface IDbAccessAiClient
{
    Task<DbAccessAiResult> CompleteAsync(DbAccessAiRequest request, CancellationToken ct);
}

public sealed class DbAccessAiUnavailableException(string reason) : Exception(reason);

/// <summary>Pure prompt building, so data minimization is testable without calling the API.</summary>
public static class DbAccessAiPrompt
{
    /// <summary>Stable instructions (cached with the schema block that follows them).</summary>
    public const string Instructions = """
        You are the SQL assistant of a PostgreSQL console used by operators. Statements you write are only suggestions:
        the user reviews them and runs them through a gateway that checks, limits, masks and audits every statement.

        Rules:
        - Use only the schemas, tables and columns listed in the schema below. Never invent names; if something needed
          is not listed, say so in a warning and leave sql empty.
        - Write PostgreSQL. Quote identifiers that need quoting. Prefer explicit column lists over SELECT * for
          wide tables, and add LIMIT for exploratory reads.
        - Values in the statements you are given were replaced by placeholders ($1, $2, ...). Keep placeholders as they
          are; never guess the original values.
        - Columns marked "masked" hide their values from this user. Do not write expressions meant to reveal or infer a
          masked value (length, substring, comparisons, hashing); mention in a warning when a request would need that.
        - Writes (INSERT/UPDATE/DELETE) must target rows by key or a precise WHERE clause; never write an UPDATE or
          DELETE without WHERE. Never write DDL, COPY, DO blocks, or statements that change session settings.
        - Answer only with the JSON object requested: sql (the statement, or empty when there is nothing to run),
          explanation (short, plain language), warnings (list of short strings, possibly empty).
        """;

    public static string Effort(string mode) => mode == DbAccessAiModes.Explain ? "low" : "medium";

    /// <summary>
    /// Schema text from the gateway schema (contract 16.2): table names, column names and types, keys; a masked column
    /// is sent by name with "masked" and no type detail beyond that. No row counts, defaults, function bodies or data.
    /// </summary>
    public static string SchemaBlock(JsonElement schema, int maxChars)
    {
        var text = new StringBuilder("Database schema (tables visible to this user):\n");
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("schemas", out var schemas) || schemas.ValueKind != JsonValueKind.Array)
            return text.Append("(schema unavailable)\n").ToString();
        foreach (var s in schemas.EnumerateArray())
        {
            var schemaName = Str(s, "name");
            if (schemaName is null || !s.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array) continue;
            foreach (var t in tables.EnumerateArray())
            {
                var tableName = Str(t, "name");
                if (tableName is null) continue;
                var line = new StringBuilder($"{schemaName}.{tableName}");
                if (Str(t, "kind") is { } kind && kind != "table") line.Append($" [{kind}]");
                line.Append('(');
                var first = true;
                if (t.TryGetProperty("columns", out var columns) && columns.ValueKind == JsonValueKind.Array)
                    foreach (var c in columns.EnumerateArray())
                    {
                        var name = Str(c, "name");
                        if (name is null) continue;
                        line.Append(first ? "" : ", ").Append(name);
                        first = false;
                        var masked = c.TryGetProperty("masked", out var m) && m.ValueKind == JsonValueKind.True;
                        if (masked) line.Append(" masked");
                        else if (Str(c, "type") is { Length: > 0 } type) line.Append(' ').Append(type);
                        if (c.TryGetProperty("pk", out var pk) && pk.ValueKind == JsonValueKind.True) line.Append(" PK");
                    }
                line.Append(')');
                if (t.TryGetProperty("foreign_keys", out var fks) && fks.ValueKind == JsonValueKind.Array)
                    foreach (var fk in fks.EnumerateArray())
                    {
                        var cols = Strs(fk, "columns");
                        var refTable = Str(fk, "ref_table");
                        if (cols.Count == 0 || refTable is null) continue;
                        line.Append($" FK({string.Join(",", cols)})->{Str(fk, "ref_schema") ?? schemaName}.{refTable}({string.Join(",", Strs(fk, "ref_columns"))})");
                    }
                if (text.Length + line.Length + 1 > maxChars)
                    return text.Append("(schema truncated)\n").ToString();
                text.Append(line).Append('\n');
            }
        }
        return text.ToString();
    }

    /// <summary>The mode-specific user turn. SQL must already be gateway-normalized; the error keeps sqlstate and message only.</summary>
    public static string UserContent(string mode, string? description, string? normalizedSql, string? sqlstate, string? message) => mode switch
    {
        DbAccessAiModes.Write => $"Write one PostgreSQL statement for this request:\n{description}",
        DbAccessAiModes.Explain => $"Explain what this statement does, step by step, and note risks or performance concerns:\n{normalizedSql}",
        _ => $"This statement failed. Explain why and give a corrected statement.\nStatement:\n{normalizedSql}\nError: [{sqlstate}] {message}",
    };

    /// <summary>JSON schema of the structured answer.</summary>
    public static readonly string OutputSchemaJson = """
        {"type":"object","properties":{"sql":{"type":"string"},"explanation":{"type":"string"},"warnings":{"type":"array","items":{"type":"string"}}},"required":["sql","explanation","warnings"],"additionalProperties":false}
        """;

    /// <summary>Hash of what was sent (for the audit: the content itself is never stored).</summary>
    public static string PromptHash(DbAccessAiRequest request) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.SchemaBlock + "\u0000" + request.UserContent))).ToLowerInvariant();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<string> Strs(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
}
