using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using His.Hope.IdentityService.Application.DbAccess;
using Microsoft.Extensions.Options;

namespace His.Hope.IdentityService.Api.DbAccess;

/// <summary>
/// Design 18.3 on the official Anthropic C# SDK: Claude Opus 5.5 with adaptive thinking, effort low (explain) or
/// medium (write/fix), structured output {sql, explanation, warnings}, the instructions and schema in the system
/// prompt with a cache breakpoint on the schema block, and server-side refusal fallbacks ("default").
/// The API key is read from the Vault-rendered file on each call.
/// </summary>
public sealed class AnthropicDbAccessAiClient(IOptionsMonitor<DbAccessAiOptions> options) : IDbAccessAiClient
{
    public async Task<DbAccessAiResult> CompleteAsync(DbAccessAiRequest request, CancellationToken ct)
    {
        var settings = options.CurrentValue;
        string apiKey;
        try
        {
            apiKey = (await File.ReadAllTextAsync(settings.ApiKeyFile, ct)).Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new DbAccessAiUnavailableException("api_key_unreadable");
        }
        if (apiKey.Length == 0)
            throw new DbAccessAiUnavailableException("api_key_missing");

        AnthropicClient client = new() { ApiKey = apiKey };
        var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(DbAccessAiPrompt.OutputSchemaJson)!;
        var response = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = request.MaxTokens,
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = request.Effort == "low" ? Effort.Low : Effort.Medium,
                Format = new BetaJsonOutputFormat { Schema = schema },
            },
            System = new List<BetaTextBlockParam>
            {
                new() { Text = request.Instructions },
                // The schema changes rarely per database: cache the stable prefix (instructions + schema).
                new() { Text = request.SchemaBlock, CacheControl = new BetaCacheControlEphemeral() },
            },
            Messages = [new BetaUserMessageParam { Content = request.UserContent }],
        }, ct);

        var usage = response.Usage;
        if (response.StopReason == "refusal")
            return new DbAccessAiResult("", "", [], response.Model, usage.InputTokens, usage.OutputTokens,
                usage.CacheReadInputTokens ?? 0, true, response.StopDetails?.Category);

        var text = string.Concat(response.Content.Select(block => block.Value).OfType<BetaTextBlock>().Select(block => block.Text));
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        var warnings = root.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array
            ? w.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
            : [];
        return new DbAccessAiResult(
            root.TryGetProperty("sql", out var sql) ? sql.GetString() ?? "" : "",
            root.TryGetProperty("explanation", out var explanation) ? explanation.GetString() ?? "" : "",
            warnings, response.Model, usage.InputTokens, usage.OutputTokens, usage.CacheReadInputTokens ?? 0, false, null);
    }
}
