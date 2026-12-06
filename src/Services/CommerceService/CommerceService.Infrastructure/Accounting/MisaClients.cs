using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Infrastructure.Accounting;

/// <summary>Outcome of one MISA call: success, or MISA's error code and message (never a secret).</summary>
public sealed record MisaCallResult(bool Success, string ErrorCode, string ErrorMessage, JsonElement Data)
{
    public static MisaCallResult Fail(string code, string message) => new(false, code, message, default);
}

/// <summary>
/// MISA AMIS Kế toán Open API (developer.misa.vn/apis/amiskt/v1). The ClientID header names the app; the access code an
/// AMIS admin generated is exchanged for a token (cached until shortly before it expires). Pushes are asynchronous: a
/// successful call only means queued, the result arrives on the callback.
/// </summary>
public sealed class MisaAmisClient(IHttpClientFactory httpClients, IOptionsMonitor<CommerceMisaOptions> options, TimeProvider clock)
{
    public const string HttpClientName = "misa-amis";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);
    private readonly SemaphoreSlim tokenLock = new(1, 1);
    private string? token;
    private DateTimeOffset tokenExpires;
    private readonly Dictionary<int, (DateTimeOffset At, IReadOnlyList<JsonElement> Rows)> dictionaries = new();

    private CommerceMisaAmisOptions Settings => options.CurrentValue.Amis;

    private HttpClient Client()
    {
        var client = httpClients.CreateClient(HttpClientName);
        client.BaseAddress ??= new Uri(Settings.BaseUrl.TrimEnd('/') + "/");
        return client;
    }

    private async Task<(string? Token, MisaCallResult? Error)> TokenAsync(bool renew, CancellationToken ct)
    {
        await tokenLock.WaitAsync(ct);
        try
        {
            if (!renew && token is not null && clock.GetUtcNow() < tokenExpires) return (token, null);
            using var request = new HttpRequestMessage(HttpMethod.Post, "amiskt/v1/token")
            {
                Content = JsonContent.Create(new { access_code = Settings.AccessCode, org_company_code = Settings.OrgCompanyCode }),
            };
            request.Headers.Add("ClientID", Settings.ClientId);
            var result = await SendAsync(request, ct);
            if (!result.Success) return (null, result);
            var data = result.Data;
            var value = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("access_token", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(value)) return (null, MisaCallResult.Fail("InvalidToken", "AMIS returned no access token."));
            // expired_time is local Vietnam time without an offset; renew an hour early to stay clear of it.
            var expires = data.TryGetProperty("expired_time", out var e) && DateTime.TryParse(e.GetString(), out var local)
                ? new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(7))
                : clock.GetUtcNow().AddHours(12);
            token = value;
            tokenExpires = expires.AddHours(-1);
            return (token, null);
        }
        finally
        {
            tokenLock.Release();
        }
    }

    private async Task<MisaCallResult> CallAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (accessToken, error) = await TokenAsync(renew: attempt > 0, ct);
            if (accessToken is null) return error!;
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: Json) };
            request.Headers.Add("ClientID", Settings.ClientId);
            request.Headers.Add("X-MISA-AccessToken", accessToken);
            var result = await SendAsync(request, ct);
            if (result.ErrorCode is "InvalidToken" or "ExpiredToken" or "InvalidAccessToken" && attempt == 0) continue;
            return result;
        }
        return MisaCallResult.Fail("InvalidToken", "AMIS refused a fresh token.");
    }

    private async Task<MisaCallResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await Client().SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return MisaCallResult.Fail("TooManyRequests", "AMIS rate limit.");
            if (string.IsNullOrWhiteSpace(text)) return MisaCallResult.Fail($"Http{(int)response.StatusCode}", "Empty response from AMIS.");
            if (!text.TrimStart().StartsWith('{')) return MisaCallResult.Fail($"Http{(int)response.StatusCode}", Snippet(text));
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var success = Bool(root, "Success");
            return new MisaCallResult(success && response.IsSuccessStatusCode, Str(root, "ErrorCode"), Str(root, "ErrorMessage"),
                root.TryGetProperty("Data", out var data) ? data.Clone() : default);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return MisaCallResult.Fail("Unreachable", ex.GetType().Name);
        }
    }

    /// <summary>Signs in and reads one branch: proves ClientID, access code and company code without writing anything.</summary>
    public Task<MisaCallResult> CheckAsync(CancellationToken ct) =>
        CallAsync(HttpMethod.Post, "amiskt/v1/get_dictionary",
            new { data_type = 6, skip = 0, take = 1, last_sync_time = (string?)null, branch_id = (Guid?)null }, ct);

    /// <summary>A short, single-line excerpt of a non-JSON response (an HTML error page), for the operator.</summary>
    public static string Snippet(string text)
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", " ");
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\s+", " ").Trim();
        return plain.Length > 200 ? plain[..200] : plain;
    }

    /// <summary>Queues vouchers (sales vouchers, receipts) as proposals in AMIS.</summary>
    public Task<MisaCallResult> SaveVouchersAsync(IReadOnlyList<object> vouchers, CancellationToken ct) =>
        CallAsync(HttpMethod.Post, "amiskt/v1/save", new { org_company_code = Settings.OrgCompanyCode, voucher = vouchers, dictionary = Array.Empty<object>() }, ct);

    /// <summary>Queues new dictionary records (here: customers).</summary>
    public Task<MisaCallResult> SaveDictionaryAsync(IReadOnlyList<object> records, CancellationToken ct) =>
        CallAsync(HttpMethod.Post, "amiskt/v1/save_dictionary", new { org_company_code = Settings.OrgCompanyCode, dictionary = records }, ct);

    /// <summary>Errors AMIS recorded for pushes between two dates (the fallback when a callback was missed).</summary>
    public Task<MisaCallResult> CallbackErrorsAsync(DateOnly from, DateOnly to, int skip, int take, CancellationToken ct) =>
        CallAsync(HttpMethod.Post, "amiskt/v1/get_call_back_detail_error",
            new { from_date = from.ToString("yyyy-MM-dd"), to_date = to.ToString("yyyy-MM-dd"), skip = skip.ToString(), take = take.ToString() }, ct);

    /// <summary>
    /// A whole AMIS dictionary (1 customers, 2 items, 3 warehouses, 6 branches, 8 bank accounts), cached for ten
    /// minutes. Null when AMIS could not be read.
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>?> DictionaryAsync(int dataType, bool refresh, CancellationToken ct)
    {
        lock (dictionaries)
            if (!refresh && dictionaries.TryGetValue(dataType, out var cached) && clock.GetUtcNow() - cached.At < TimeSpan.FromMinutes(10))
                return cached.Rows;
        var rows = new List<JsonElement>();
        for (var skip = 0; skip < 20_000; skip += 1000)
        {
            var result = await CallAsync(HttpMethod.Post, "amiskt/v1/get_dictionary",
                new { data_type = dataType, skip, take = 1000, last_sync_time = (string?)null, branch_id = Settings.BranchId }, ct);
            if (!result.Success) return null;
            var page = result.Data.ValueKind switch
            {
                JsonValueKind.Array => result.Data,
                JsonValueKind.String when result.Data.GetString() is { Length: > 0 } text => JsonDocument.Parse(text).RootElement,
                _ => default,
            };
            if (page.ValueKind != JsonValueKind.Array) break;
            var count = 0;
            foreach (var row in page.EnumerateArray()) { rows.Add(row.Clone()); count++; }
            if (count < 1000) break;
        }
        lock (dictionaries) dictionaries[dataType] = (clock.GetUtcNow(), rows);
        return rows;
    }

    public static bool Bool(JsonElement root, string name) =>
        TryGet(root, name, out var value) && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var b) && b));

    public static string Str(JsonElement root, string name) =>
        TryGet(root, name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => value.ToString(),
        } : "";

    /// <summary>MISA mixes PascalCase and camelCase envelopes; property names are matched without case.</summary>
    public static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        value = default;
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in root.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) { value = property.Value; return true; }
        return false;
    }
}

/// <summary>One invoice meInvoice issued (or already had for the RefID).</summary>
public sealed record MeInvoiceIssued(string TransactionId, string InvSeries, string InvNo, string InvDate);

/// <summary>
/// MISA meInvoice (developer.misa.vn/apis/itg/meinvoice). Token from ClientID + ClientSecret + seller tax code and a
/// meInvoice account (valid 14 days, reused). Invoices are issued one at a time per series and signed by MISA's HSM
/// (SignType 2). RefID is the order: a repeated RefID never issues a second invoice, it is looked up instead.
/// </summary>
public sealed class MeInvoiceClient(IHttpClientFactory httpClients, IOptionsMonitor<CommerceMisaOptions> options, TimeProvider clock)
{
    public const string HttpClientName = "misa-meinvoice";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);
    private readonly SemaphoreSlim tokenLock = new(1, 1);
    private string? token;
    private DateTimeOffset tokenExpires;

    private CommerceMisaMeInvoiceOptions Settings => options.CurrentValue.MeInvoice;

    private HttpClient Client()
    {
        var client = httpClients.CreateClient(HttpClientName);
        client.BaseAddress ??= new Uri(Settings.BaseUrl.TrimEnd('/') + "/");
        return client;
    }

    private async Task<(string? Token, MisaCallResult? Error)> TokenAsync(bool renew, CancellationToken ct)
    {
        await tokenLock.WaitAsync(ct);
        try
        {
            if (!renew && token is not null && clock.GetUtcNow() < tokenExpires) return (token, null);
            using var request = new HttpRequestMessage(HttpMethod.Post, "invoice/token")
            {
                Content = JsonContent.Create(new { taxcode = Settings.TaxCode, username = Settings.Username, password = Settings.Password }),
            };
            request.Headers.Add("ClientID", Settings.ClientId);
            request.Headers.Add("ClientSecret", Settings.ClientSecret);
            var result = await SendAsync(request, ct);
            if (!result.Success) return (null, result);
            // meInvoice results carry the whole envelope; the token is its Data.
            var value = MisaAmisClient.TryGet(result.Data, "Data", out var data) && data.ValueKind == JsonValueKind.String ? data.GetString() : null;
            if (string.IsNullOrWhiteSpace(value)) return (null, MisaCallResult.Fail("InvalidTokenCode", "meInvoice returned no token."));
            token = value;
            tokenExpires = clock.GetUtcNow().AddDays(13);
            return (token, null);
        }
        finally
        {
            tokenLock.Release();
        }
    }

    private async Task<MisaCallResult> CallAsync(string path, object body, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (accessToken, error) = await TokenAsync(renew: attempt > 0, ct);
            if (accessToken is null) return error!;
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
            request.Headers.Add("ClientID", Settings.ClientId);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            var result = await SendAsync(request, ct);
            if (result.ErrorCode is "TokenExpiredCode" or "UnAuthorize" or "InvalidTokenCode" && attempt == 0) continue;
            return result;
        }
        return MisaCallResult.Fail("UnAuthorize", "meInvoice refused a fresh token.");
    }

    private async Task<MisaCallResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await Client().SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return MisaCallResult.Fail("TooManyRequests", "meInvoice rate limit.");
            if (response.StatusCode == HttpStatusCode.Unauthorized) return MisaCallResult.Fail("UnAuthorize", "meInvoice: unauthorized.");
            if (string.IsNullOrWhiteSpace(text)) return MisaCallResult.Fail($"Http{(int)response.StatusCode}", "Empty response from meInvoice.");
            if (!text.TrimStart().StartsWith('{')) return MisaCallResult.Fail($"Http{(int)response.StatusCode}", MisaAmisClient.Snippet(text));
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var code = MisaAmisClient.Str(root, "ErrorCode");
            var message = MisaAmisClient.Str(root, "DescriptionErrorCode");
            if (message.Length == 0) message = MisaAmisClient.Str(root, "Errors");
            return new MisaCallResult(MisaAmisClient.Bool(root, "Success") && response.IsSuccessStatusCode && code.Length == 0, code, message, root.Clone());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return MisaCallResult.Fail("Unreachable", ex.GetType().Name);
        }
    }

    /// <summary>Checks the account can sign in (no invoice is created).</summary>
    public async Task<MisaCallResult> SignInAsync(CancellationToken ct)
    {
        var (accessToken, error) = await TokenAsync(renew: true, ct);
        return accessToken is null ? error! : new MisaCallResult(true, "", "", default);
    }

    /// <summary>Issues one invoice. On success the issued numbers; a duplicate RefID is resolved by looking it up.</summary>
    public async Task<(MeInvoiceIssued? Issued, MisaCallResult Result)> PublishAsync(object invoiceData, string refId, CancellationToken ct)
    {
        var result = await CallAsync("invoice/publishing", new { SignType = 2, InvoiceData = new[] { invoiceData } }, ct);
        var items = ResultItems(result.Data, "publishInvoiceResult");
        var item = items.FirstOrDefault();
        var itemError = item.ValueKind == JsonValueKind.Object ? MisaAmisClient.Str(item, "ErrorCode") : "";
        if (result.Success && item.ValueKind == JsonValueKind.Object && itemError.Length == 0)
            return (Issued(item), result);
        var code = result.ErrorCode.Length > 0 ? result.ErrorCode : itemError;
        if (code is "DuplicateRefID" or "DuplicateInvoiceRefID")
        {
            var existing = await StatusByRefIdAsync(refId, ct);
            if (existing.Issued is not null) return existing;
        }
        return (null, result.Success ? MisaCallResult.Fail(code.Length > 0 ? code : "InvalidInvoiceData", result.ErrorMessage) : result with { ErrorCode = code });
    }

    /// <summary>The invoice issued for a RefID, if any (the safe way to recover after a timeout).</summary>
    public async Task<(MeInvoiceIssued? Issued, MisaCallResult Result)> StatusByRefIdAsync(string refId, CancellationToken ct)
    {
        var path = $"invoice/status?inputType=2&invoiceWithCode={(Settings.WithCode ? "true" : "false")}&invoiceCalcu=false";
        var result = await CallAsync(path, new[] { refId }, ct);
        if (!result.Success) return (null, result);
        foreach (var row in ResultItems(result.Data, "Data"))
            if (MisaAmisClient.Str(row, "StatusCode") == "1" && MisaAmisClient.Str(row, "TransactionID").Length > 0)
                return (Issued(row), result);
        return (null, MisaCallResult.Fail("InvoiceNotFound", "No issued invoice for this RefID."));
    }

    private static MeInvoiceIssued Issued(JsonElement row) => new(
        MisaAmisClient.Str(row, "TransactionID"), MisaAmisClient.Str(row, "InvSeries"), MisaAmisClient.Str(row, "InvNo"), MisaAmisClient.Str(row, "InvDate"));

    /// <summary>A result list that MISA sends either as an array or as a JSON string holding one.</summary>
    private static IReadOnlyList<JsonElement> ResultItems(JsonElement root, string name)
    {
        if (!MisaAmisClient.TryGet(root, name, out var value)) return [];
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
        {
            try { value = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { return []; }
        }
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(x => x.Clone()).ToArray() : [];
    }
}
