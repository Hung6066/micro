using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Customer;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

internal static class CommerceCustomerEndpoints
{
    public static void MapCommerceCustomerEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/cart", async (
            HttpContext context,
            ICommerceCustomerWorkflow workflow,
            CommerceBuyerContextResolver buyers) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);

            var cart = await workflow.GetCartAsync(tenantKey, buyer.CartOwnerKey, context.RequestAborted);
            return Results.Ok(new CartDto(
                cart.TenantKey,
                cart.Lines.Select(line => new CartLineDto(line.ProductId, line.Quantity)).ToArray()));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerRead,
            AuthorizationPolicyNames.Permissions.CommerceCatalogView);

        commerce.MapPut("/cart", async (
            HttpContext context,
            ICommerceCustomerWorkflow workflow,
            CommerceBuyerContextResolver buyers,
            UpdateCartRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);

            var cart = await workflow.UpdateCartAsync(
                tenantKey,
                buyer.CartOwnerKey,
                request.Lines.Select(line => new CommerceCartLineSnapshot(line.ProductId, line.Quantity)).ToArray(),
                context.RequestAborted);
            return Results.Ok(new CartDto(
                cart.TenantKey,
                cart.Lines.Select(line => new CartLineDto(line.ProductId, line.Quantity)).ToArray()));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceCatalogView);

        commerce.MapGet("/profile", async (
            HttpContext context,
            ICommerceCustomerWorkflow workflow) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var profile = await workflow.GetProfileAsync(
                tenantKey,
                userId,
                context.User.GetEmail(),
                context.RequestAborted);
            return Results.Ok(profile);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerRead,
            AuthorizationPolicyNames.Permissions.CommerceProfileManage);

        commerce.MapPut("/profile", async (
            HttpContext context,
            ICommerceCustomerWorkflow workflow,
            UpdateProfileRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();
            if (!CommerceCustomerWorkflow.IsValidTaxCode(request.TaxCode))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["taxCode"] = ["Tax code must be a 10-digit MST (optionally -NNN for a branch) or a 12-digit CCCD."],
                });
            if (request.CompanyAddress is { Length: > 500 })
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["companyAddress"] = ["Company address is limited to 500 characters."],
                });

            var profile = await workflow.UpdateProfileAsync(
                tenantKey,
                userId,
                context.User.GetEmail(),
                request.DisplayName,
                request.Phone,
                request.CompanyName,
                context.RequestAborted,
                request.TaxCode,
                request.CompanyAddress);
            return Results.Ok(profile);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceProfileManage);

        // Operator-only: the buyers of the tenant with their company and price tier.
        commerce.MapGet("/admin/customers", async (
            HttpContext context,
            ICommerceProfilePersistence profiles,
            string? search,
            int? page,
            int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            var rows = await profiles.ListProfilesAsync(tenantKey, search, (current - 1) * size, size + 1, context.RequestAborted);
            return Results.Ok(new
            {
                items = rows.Take(size).ToArray(),
                page = current,
                pageSize = size,
                hasMore = rows.Count > size,
            });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        // Operator-only: the price tier decides which unit price a buyer pays, so the buyer
        // cannot set it on their own profile.
        commerce.MapPut("/admin/customers/{userId}/price-tier", async (
            string userId,
            HttpContext context,
            ICommerceCustomerWorkflow workflow,
            ILoggerFactory loggerFactory,
            SetPriceTierRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var profile = await workflow.SetPriceTierAsync(tenantKey, userId.Trim(), request.PriceTier, context.RequestAborted);
            if (profile is null)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["priceTier"] = ["Price tier must be standard, wholesale or distributor."],
                });

            loggerFactory.CreateLogger("Commerce.PriceTier").LogInformation(
                "Price tier for buyer {BuyerUserId} in tenant {TenantKey} set to {PriceTier} by {ActorUserId}",
                userId, tenantKey, profile.PriceTier, context.User.GetUserId());
            return Results.Ok(profile);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        commerce.MapGet("/notifications", async (
            HttpContext context,
            ICommerceCustomerWorkflow workflow) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var items = await workflow.GetNotificationsAsync(tenantKey, userId, context.RequestAborted);
            return Results.Ok(new { items });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerRead,
            AuthorizationPolicyNames.Permissions.CommerceNotificationsView);

        commerce.MapPatch("/notifications/{notificationId:guid}/read", async (
            Guid notificationId,
            HttpContext context,
            ICommerceCustomerWorkflow workflow) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            await workflow.MarkNotificationAsReadAsync(
                notificationId,
                tenantKey,
                userId,
                context.RequestAborted);
            return Results.NoContent();
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceNotificationsView);
    }
}
