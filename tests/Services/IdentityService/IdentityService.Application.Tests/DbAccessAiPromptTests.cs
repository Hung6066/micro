using System.Text.Json;
using His.Hope.IdentityService.Application.DbAccess;
using Xunit;

namespace His.Hope.IdentityService.Application.Tests;

/// <summary>Design 18.3: what reaches the model is minimized (schema metadata only, masked columns by name only).</summary>
public sealed class DbAccessAiPromptTests
{
    private const string Schema = """
        {"schemas":[{"name":"public","tables":[
          {"name":"customers","kind":"table","row_estimate":1200,"columns":[
            {"name":"id","type":"uuid","pk":true,"default":"gen_random_uuid()"},
            {"name":"email","type":"text","masked":true,"classification":"secret"},
            {"name":"created_at","type":"timestamptz"}]},
          {"name":"orders","kind":"table","columns":[{"name":"id","type":"bigint","pk":true},{"name":"customer_id","type":"uuid"}],
           "foreign_keys":[{"columns":["customer_id"],"ref_schema":"public","ref_table":"customers","ref_columns":["id"]}]},
          {"name":"order_totals","kind":"view","columns":[{"name":"total","type":"numeric"}]}]}]}
        """;

    [Fact]
    public void Schema_block_keeps_names_types_and_keys_but_not_masked_types_defaults_counts_or_classes()
    {
        using var json = JsonDocument.Parse(Schema);
        var block = DbAccessAiPrompt.SchemaBlock(json.RootElement, 10_000);

        Assert.Contains("public.customers(id uuid PK, email masked, created_at timestamptz)", block);
        Assert.Contains("public.orders(id bigint PK, customer_id uuid) FK(customer_id)->public.customers(id)", block);
        Assert.Contains("public.order_totals [view](total numeric)", block);
        Assert.DoesNotContain("1200", block);
        Assert.DoesNotContain("gen_random_uuid", block);
        Assert.DoesNotContain("secret", block);
        Assert.DoesNotContain("email text", block);
    }

    [Fact]
    public void Schema_block_is_truncated_to_the_limit_and_tolerates_a_bad_shape()
    {
        using var json = JsonDocument.Parse(Schema);
        var block = DbAccessAiPrompt.SchemaBlock(json.RootElement, 120);
        Assert.True(block.Length <= 120 + "(schema truncated)\n".Length);
        Assert.EndsWith("(schema truncated)\n", block);

        using var bad = JsonDocument.Parse("""{"tables":[]}""");
        Assert.Contains("(schema unavailable)", DbAccessAiPrompt.SchemaBlock(bad.RootElement, 1000));
    }

    [Fact]
    public void User_content_per_mode_and_effort()
    {
        Assert.Contains("orders per day", DbAccessAiPrompt.UserContent(DbAccessAiModes.Write, "orders per day", null, null, null));
        Assert.Contains("WHERE id = $1", DbAccessAiPrompt.UserContent(DbAccessAiModes.Explain, null, "SELECT * FROM t WHERE id = $1", null, null));
        var fix = DbAccessAiPrompt.UserContent(DbAccessAiModes.Fix, null, "SELECT nme FROM t", "42703", "column \"nme\" does not exist");
        Assert.Contains("[42703]", fix);
        Assert.Contains("SELECT nme FROM t", fix);

        Assert.Equal("low", DbAccessAiPrompt.Effort(DbAccessAiModes.Explain));
        Assert.Equal("medium", DbAccessAiPrompt.Effort(DbAccessAiModes.Write));
        Assert.Equal("medium", DbAccessAiPrompt.Effort(DbAccessAiModes.Fix));
    }

    [Fact]
    public void Prompt_hash_is_stable_and_depends_on_what_was_sent()
    {
        var a = new DbAccessAiRequest("write", "i", "schema", "content", "medium", 1000, "m");
        Assert.Equal(DbAccessAiPrompt.PromptHash(a), DbAccessAiPrompt.PromptHash(a with { Model = "other" }));
        Assert.NotEqual(DbAccessAiPrompt.PromptHash(a), DbAccessAiPrompt.PromptHash(a with { UserContent = "other" }));
        Assert.Matches("^[0-9a-f]{64}$", DbAccessAiPrompt.PromptHash(a));
    }

    [Fact]
    public void Output_schema_is_valid_json_requiring_the_three_fields()
    {
        using var json = JsonDocument.Parse(DbAccessAiPrompt.OutputSchemaJson);
        Assert.Equal(["sql", "explanation", "warnings"], json.RootElement.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        Assert.False(json.RootElement.GetProperty("additionalProperties").GetBoolean());
    }
}
