using System.Text.Json;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Accounting;
using His.Hope.CommerceService.Infrastructure.Accounting;
using His.Hope.SharedKernel.Authorization;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Api;

public sealed record SaveMisaMappingRequest(string? ItemCode, string? ItemName, string? UnitName, string? StockCode, int? ItemType, string? SaleAccount);

/// <summary>
/// MISA integration over HTTP: the AMIS callback (anonymous, HMAC-signed with the ClientID) and the operator screens
/// (status, the document queue with retry, SKU → AMIS item mapping, a sign-in check). Secrets never leave the service.
/// </summary>
internal static class CommerceMisaEndpoints
{
    public static void MapCommerceMisaCallback(this WebApplication app)
    {
        app.MapPost("/api/v1/commerce/webhooks/misa-amis", async (HttpRequest request, IOptionsMonitor<CommerceMisaOptions> options, CancellationToken ct) =>
        {
            var settings = options.CurrentValue;
            if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Amis.ClientId))
                return Results.Json(new { Success = false, ErrorCode = "NotConfigured", ErrorMessage = "MISA sync is off." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            string body;
            using (var reader = new StreamReader(request.Body))
                body = await reader.ReadToEndAsync(ct);
            if (body.Length > 2_000_000) return Results.Json(new { Success = false, ErrorCode = "InvalidParam", ErrorMessage = "Too large" }, statusCode: 413);

            string data, signature;
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                data = MisaAmisClient.Str(root, "data");
                signature = MisaAmisClient.Str(root, "signature");
            }
            catch (JsonException)
            {
                return Results.Json(new { Success = false, ErrorCode = "InvalidParam", ErrorMessage = "Invalid JSON" }, statusCode: 400);
            }
            if (!MisaDocuments.AmisSignatureValid(data, signature, settings.Amis.ClientId.Trim()))
                return Results.Json(new { Success = false, ErrorCode = "InvalidParam", ErrorMessage = "Signature invalid" }, statusCode: 401);

            var results = CommerceMisaSync.ParseCallbackData(JsonDocument.Parse(JsonSerializer.Serialize(data)).RootElement);
            if (results.Count > 0 && request.HttpContext.RequestServices.GetService<CommerceMisaSync>() is { } sync)
                await sync.ApplyCallbackAsync(results, ct);
            return Results.Json(new { Success = true, ErrorMessage = "" });
        }).AllowAnonymous();
    }

    public static void MapCommerceMisaEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/admin/misa/status", async (HttpContext context, IOptionsMonitor<CommerceMisaOptions> options) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var settings = options.CurrentValue;
            var counts = context.RequestServices.GetService<CommerceMisaSync>() is { } sync
                ? await sync.CountsAsync(tenantKey, context.RequestAborted)
                : new Dictionary<string, int>();
            return Results.Ok(new
            {
                enabled = settings.Enabled && string.Equals(settings.TenantKey, tenantKey, StringComparison.OrdinalIgnoreCase),
                syncFrom = settings.SyncFrom,
                amis = new
                {
                    enabled = settings.Amis.Enabled,
                    configured = settings.Amis.Configured,
                    orgCompanyCode = settings.Amis.OrgCompanyCode,
                    branchConfigured = settings.Amis.BranchId is not null,
                    bankAccountConfigured = !string.IsNullOrWhiteSpace(settings.Amis.BankAccountNumber),
                    retailCustomerCode = settings.Amis.RetailCustomerCode,
                    shippingItemCode = settings.Amis.ShippingItemCode,
                    saleWithOutward = settings.Amis.SaleWithOutward,
                    accounts = settings.Amis.Accounts,
                },
                meInvoice = new
                {
                    enabled = settings.MeInvoice.Enabled,
                    configured = settings.MeInvoice.Configured,
                    taxCode = settings.MeInvoice.TaxCode,
                    invSeries = settings.MeInvoice.InvSeries,
                    sendEmail = settings.MeInvoice.SendEmail,
                    includePersonalOrders = settings.MeInvoice.IncludePersonalOrders,
                },
                counts,
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapGet("/admin/misa/items", async (HttpContext context, string? target, string? status, int? page) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceMisaSync>() is not { } sync) return Results.Ok(new { items = Array.Empty<object>() });
            var current = Math.Max(1, page ?? 1);
            var rows = await sync.ListAsync(tenantKey, target?.Trim().ToLowerInvariant(), status?.Trim().ToLowerInvariant(), (current - 1) * 50, 51, context.RequestAborted);
            return Results.Ok(new { items = rows.Take(50), page = current, hasMore = rows.Count > 50 });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/admin/misa/items/{id:guid}/retry", async (Guid id, HttpContext context) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceMisaSync>() is not { } sync) return Problem(StatusCodes.Status503ServiceUnavailable, "misa_needs_database");
            return await sync.RetryAsync(tenantKey, id, context.RequestAborted) ? Results.NoContent() : Problem(StatusCodes.Status404NotFound, "not_found");
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);

        commerce.MapGet("/admin/misa/mappings", async (HttpContext context) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceMisaSync>() is not { } sync) return Results.Ok(new { items = Array.Empty<object>() });
            return Results.Ok(new { items = await sync.MappingsAsync(tenantKey, context.RequestAborted) });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPut("/admin/misa/mappings/{sku}", async (string sku, HttpContext context, SaveMisaMappingRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var input = new CommerceMisaMappingInput(request.ItemCode ?? "", request.ItemName ?? "", request.UnitName ?? "", request.StockCode ?? "",
                request.ItemType ?? 1, request.SaleAccount ?? "");
            if (input.ItemCode.Length > 100 || input.ItemName.Length > 500 || input.UnitName.Length > 50 || input.StockCode.Length > 50 ||
                input.SaleAccount.Length > 20 || input.ItemType is < 0 or > 4)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemCode"] = ["Mapping fields are too long or the item type is unknown."] });
            if (context.RequestServices.GetService<CommerceMisaSync>() is not { } sync) return Problem(StatusCodes.Status503ServiceUnavailable, "misa_needs_database");
            return await sync.SaveMappingAsync(tenantKey, sku.Trim(), input, context.User.GetUserId() ?? "operator", context.RequestAborted)
                ? Results.NoContent()
                : Problem(StatusCodes.Status404NotFound, "not_found");
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);

        commerce.MapGet("/admin/misa/amis-items", async (HttpContext context, bool? refresh, IOptionsMonitor<CommerceMisaOptions> options) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (!options.CurrentValue.Amis.Configured || context.RequestServices.GetService<CommerceMisaSync>() is not { } sync)
                return Problem(StatusCodes.Status409Conflict, "amis_not_configured");
            var items = await sync.AmisItemsAsync(refresh == true, context.RequestAborted);
            return items is null ? Problem(StatusCodes.Status502BadGateway, "amis_unreachable") : Results.Ok(new { items });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/admin/misa/check", async (HttpContext context, IOptionsMonitor<CommerceMisaOptions> options) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var settings = options.CurrentValue;
            object? amisResult = null, meInvoiceResult = null;
            var amis = context.RequestServices.GetService<MisaAmisClient>();
            var meInvoice = context.RequestServices.GetService<MeInvoiceClient>();
            if (settings.Amis.Configured && amis is not null)
            {
                var check = await amis.CheckAsync(context.RequestAborted);
                amisResult = new { ok = check.Success, errorCode = check.ErrorCode, errorMessage = check.ErrorMessage };
            }
            if (settings.MeInvoice.CanSignIn && meInvoice is not null)
            {
                var signIn = await meInvoice.SignInAsync(context.RequestAborted);
                meInvoiceResult = new { ok = signIn.Success, errorCode = signIn.ErrorCode, errorMessage = signIn.ErrorMessage };
            }
            return Results.Ok(new { amis = amisResult, meInvoice = meInvoiceResult });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
