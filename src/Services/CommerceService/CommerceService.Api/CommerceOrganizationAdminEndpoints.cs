using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Customer;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Application.Pricing;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

public sealed record BuyerOrganizationRequest(
    string Code,
    string LegalName,
    string? TaxCode,
    string PriceTier,
    string PaymentTerms,
    decimal? CreditLimit,
    decimal? ApprovalThreshold,
    decimal? SecondApprovalThreshold,
    string? ErpCustomerCode,
    DateTimeOffset? ExpectedUpdatedAt = null)
{
    public BuyerOrganizationInput ToInput() => new(
        Code, LegalName, TaxCode, (PriceTier ?? "").Trim().ToLowerInvariant(), (PaymentTerms ?? "").Trim().ToLowerInvariant(),
        CreditLimit, ApprovalThreshold, SecondApprovalThreshold, ErpCustomerCode);
}

public sealed record BuyerOrganizationStatusRequest(string Status);

public sealed record BuyerMemberRequest(string Role, decimal? SpendingLimit);

public sealed record BuyerAddressRequest(
    string Kind,
    string Label,
    string Recipient,
    string Phone,
    string Line,
    string Ward,
    string Province,
    bool IsDefault,
    bool Active = true);

/// <summary>
/// Operator management of buyer companies (step 1 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md).
/// Buyer flows do not read these yet; that waits for Commerce:Organizations:Enabled.
/// </summary>
internal static class CommerceOrganizationAdminEndpoints
{
    public static void MapCommerceOrganizationAdminEndpoints(this RouteGroupBuilder commerce)
    {
        var organizations = commerce.MapGroup("/admin/organizations");

        organizations.MapGet("/", async (HttpContext context, ICommerceOrganizationPersistence store, string? search, string? status, int? page, int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            var rows = await store.ListAsync(tenantKey, search, string.IsNullOrWhiteSpace(status) ? null : status.Trim(), (current - 1) * size, size + 1, context.RequestAborted);
            return Results.Ok(new { items = rows.Take(size).ToArray(), page = current, pageSize = size, hasMore = rows.Count > size });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        organizations.MapPost("/", async (HttpContext context, ICommerceOrganizationPersistence store, CommercePricingPolicy pricing, BuyerOrganizationRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var input = request.ToInput();
            var errors = BuyerOrganizationRules.Validate(input);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            // A new company starts pending: it becomes active once it has a billing address.
            var created = await store.CreateAsync(new BuyerOrganizationSnapshot(
                Guid.Empty, tenantKey, input.Code, input.LegalName, input.TaxCode ?? "", BuyerOrganizationStatuses.Pending,
                CommerceCustomerWorkflow.TryNormalizePriceTier(input.PriceTier)!, input.PaymentTerms, input.CreditLimit, pricing.Currency,
                input.ApprovalThreshold, input.SecondApprovalThreshold, input.ErpCustomerCode ?? "", default, default), context.RequestAborted);
            return created is null
                ? Problem(StatusCodes.Status409Conflict, "duplicate_code_or_tax_code")
                : Results.Created($"/api/v1/commerce/admin/organizations/{created.Id}", created);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        // Step 2: merge existing buyer profiles into companies. dryRun (default true) reports without writing.
        organizations.MapPost("/backfill", async (HttpContext context, bool? dryRun) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var backfill = context.RequestServices.GetService<His.Hope.CommerceService.Infrastructure.Persistence.CommerceOrganizationBackfill>();
            if (backfill is null) return Problem(StatusCodes.Status503ServiceUnavailable, "backfill_needs_database");
            var report = await backfill.RunAsync(tenantKey, dryRun ?? true, context.RequestAborted);
            return Results.Ok(new
            {
                report.DryRun,
                report.ProfilesScanned,
                report.RetailProfiles,
                report.AlreadyMembers,
                companies = report.Groups.Count,
                report.OrdersAssigned,
                report.RfqsAssigned,
                tierRaised = report.TierRaised,
                needsReview = report.NeedsReview,
                groups = report.Groups,
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapGet("/{organizationId:guid}", async (Guid organizationId, HttpContext context, ICommerceOrganizationPersistence store) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var organization = await store.GetAsync(organizationId, tenantKey, context.RequestAborted);
            if (organization is null) return Problem(StatusCodes.Status404NotFound, "not_found");
            var members = await store.ListMembersAsync(organizationId, tenantKey, context.RequestAborted);
            var addresses = await store.ListAddressesAsync(organizationId, tenantKey, includeInactive: true, context.RequestAborted);
            return Results.Ok(new { organization, members, addresses });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        organizations.MapPut("/{organizationId:guid}", async (Guid organizationId, HttpContext context, ICommerceOrganizationPersistence store, BuyerOrganizationRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (request.ExpectedUpdatedAt is not { } expected)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["expectedUpdatedAt"] = ["Send the updatedAt you edited, to detect concurrent changes."] });
            var input = request.ToInput();
            var errors = BuyerOrganizationRules.Validate(input);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var (organization, error) = await store.UpdateAsync(organizationId, tenantKey, input, expected, context.RequestAborted);
            return error switch
            {
                null => Results.Ok(organization),
                "not_found" => Problem(StatusCodes.Status404NotFound, error),
                _ => Problem(StatusCodes.Status409Conflict, error),
            };
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapPut("/{organizationId:guid}/status", async (Guid organizationId, HttpContext context, ICommerceOrganizationPersistence store, BuyerOrganizationStatusRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var status = (request.Status ?? "").Trim().ToLowerInvariant();
            if (!BuyerOrganizationStatuses.All.Contains(status))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Status must be pending, active, suspended or closed."] });
            var (organization, error) = await store.SetStatusAsync(organizationId, tenantKey, status, context.RequestAborted);
            return error switch
            {
                null => Results.Ok(organization),
                "not_found" => Problem(StatusCodes.Status404NotFound, error),
                _ => Problem(StatusCodes.Status409Conflict, error),
            };
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapPut("/{organizationId:guid}/members/{userId}", async (Guid organizationId, string userId, HttpContext context, ICommerceOrganizationPersistence store, BuyerMemberRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var role = (request.Role ?? "").Trim().ToLowerInvariant();
            if (!BuyerMemberRoles.All.Contains(role) || string.IsNullOrWhiteSpace(userId) || userId.Length > 200 || request.SpendingLimit is < 0)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Role must be admin, approver, purchaser or viewer; spending limit cannot be negative."] });
            var member = await store.UpsertMemberAsync(organizationId, tenantKey, userId.Trim(), role, request.SpendingLimit, context.RequestAborted);
            context.RequestServices.GetService<CommerceBuyerContextResolver>()?.Forget(tenantKey, userId.Trim());
            return member is null ? Problem(StatusCodes.Status404NotFound, "not_found") : Results.Ok(member);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapDelete("/{organizationId:guid}/members/{userId}", async (Guid organizationId, string userId, HttpContext context, ICommerceOrganizationPersistence store) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var error = await store.RemoveMemberAsync(organizationId, tenantKey, userId, context.RequestAborted);
            context.RequestServices.GetService<CommerceBuyerContextResolver>()?.Forget(tenantKey, userId);
            return error switch
            {
                null => Results.NoContent(),
                "not_found" => Problem(StatusCodes.Status404NotFound, error),
                _ => Problem(StatusCodes.Status409Conflict, error),
            };
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapPost("/{organizationId:guid}/addresses", (Guid organizationId, HttpContext context, ICommerceOrganizationPersistence store, BuyerAddressRequest request) =>
            SaveAddressAsync(organizationId, Guid.Empty, context, store, request))
            .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        organizations.MapPut("/{organizationId:guid}/addresses/{addressId:guid}", (Guid organizationId, Guid addressId, HttpContext context, ICommerceOrganizationPersistence store, BuyerAddressRequest request) =>
            SaveAddressAsync(organizationId, addressId, context, store, request))
            .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);
    }

    private static async Task<IResult> SaveAddressAsync(Guid organizationId, Guid addressId, HttpContext context, ICommerceOrganizationPersistence store, BuyerAddressRequest request)
    {
        var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
        if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
        var errors = ValidateAddress(request);
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        var saved = await store.UpsertAddressAsync(new BuyerAddressSnapshot(
            addressId, tenantKey, organizationId, request.Kind.Trim().ToLowerInvariant(), request.Label ?? "", request.Recipient ?? "",
            request.Phone ?? "", request.Line, request.Ward ?? "", request.Province ?? "", request.IsDefault, request.Active), context.RequestAborted);
        return saved is null ? Problem(StatusCodes.Status404NotFound, "not_found") : Results.Ok(saved);
    }

    internal static Dictionary<string, string[]> ValidateAddress(BuyerAddressRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var kind = (request.Kind ?? "").Trim().ToLowerInvariant();
        if (kind is not (BuyerAddressKinds.Billing or BuyerAddressKinds.Shipping))
            errors["kind"] = ["Kind must be billing or shipping."];
        if (string.IsNullOrWhiteSpace(request.Line) || request.Line.Length > 300)
            errors["line"] = ["Street address is required (at most 300 characters)."];
        if ((request.Label ?? "").Length > 100 || (request.Recipient ?? "").Length > 200 || (request.Phone ?? "").Length > 50 ||
            (request.Ward ?? "").Length > 100 || (request.Province ?? "").Length > 100)
            errors["address"] = ["An address field is too long."];
        return errors;
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
