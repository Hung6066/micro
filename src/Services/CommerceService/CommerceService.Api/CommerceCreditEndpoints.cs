using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

public sealed record ReceivableEntryRequest(string Kind, decimal Amount, string? Reference, string? Note, DateTimeOffset? OccurredAt);

public sealed record CreditReviewRequest(string Decision, string? Reason);

/// <param name="Amount">Money received (credit), positive; debit lines are skipped.</param>
public sealed record BankStatementLineRequest(string? Reference, DateTimeOffset? Date, decimal Amount, string? Description);

public sealed record BankStatementImportRequest(IReadOnlyList<BankStatementLineRequest> Lines, bool DryRun = true);

/// <summary>
/// Step 6 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md: a company's receivables and credit
/// position, recording payments / credit notes / adjustments, and the credit-review queue.
/// </summary>
internal static class CommerceCreditEndpoints
{
    public static void MapCommerceCreditEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/admin/organizations/{organizationId:guid}/credit", async (Guid organizationId, HttpContext context, int? page, int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceReceivablesStore>() is not { } store) return Problem(StatusCodes.Status503ServiceUnavailable, "credit_needs_database");
            var position = await store.PositionAsync(tenantKey, organizationId, context.RequestAborted);
            if (position is null) return Problem(StatusCodes.Status404NotFound, "not_found");
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            var entries = await store.ListAsync(tenantKey, organizationId, (current - 1) * size, size + 1, context.RequestAborted);
            return Results.Ok(new
            {
                position,
                available = position.Available,
                entries = entries.Take(size).ToArray(),
                page = current,
                pageSize = size,
                hasMore = entries.Count > size,
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/admin/organizations/{organizationId:guid}/receivables", async (Guid organizationId, HttpContext context, ReceivableEntryRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var kind = (request.Kind ?? "").Trim().ToLowerInvariant();
            var errors = new Dictionary<string, string[]>();
            if (!CommerceReceivableKinds.OperatorKinds.Contains(kind)) errors["kind"] = ["Kind must be payment, credit_note or adjustment."];
            if (request.Amount == 0) errors["amount"] = ["Amount cannot be zero."];
            if ((request.Reference ?? "").Length > 200 || (request.Note ?? "").Length > 500) errors["reference"] = ["Reference (200) or note (500) is too long."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (context.RequestServices.GetService<CommerceReceivablesStore>() is not { } store) return Problem(StatusCodes.Status503ServiceUnavailable, "credit_needs_database");
            // Payments and credit notes always reduce what the company owes; adjustments keep their sign.
            var amount = kind == CommerceReceivableKinds.Adjustment ? request.Amount : -Math.Abs(request.Amount);
            var entry = await store.RecordAsync(tenantKey, organizationId, kind, amount, request.Reference ?? "", request.Note ?? "", "operator",
                request.OccurredAt ?? DateTimeOffset.UtcNow, cancellationToken: context.RequestAborted);
            return entry is null ? Problem(StatusCodes.Status404NotFound, "not_found") : Results.Ok(entry);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceReceivablesRecord);

        // Bank statement → payments: dry run (default) reports the matches, a real run records them once per bank reference.
        commerce.MapPost("/admin/receivables/bank-statement", async (HttpContext context, BankStatementImportRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (request.Lines is not { Count: > 0 } || request.Lines.Count > CommerceBankStatementImport.MaxLines ||
                request.Lines.Any(l => (l.Reference ?? "").Length > 150 || (l.Description ?? "").Length > 1000))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["lines"] = [$"1 to {CommerceBankStatementImport.MaxLines} lines; reference up to 150 and description up to 1000 characters."],
                });
            if (context.RequestServices.GetService<CommerceBankStatementImport>() is not { } import)
                return Problem(StatusCodes.Status503ServiceUnavailable, "credit_needs_database");
            var report = await import.ImportAsync(tenantKey,
                request.Lines.Select(l => new BankStatementLine(l.Reference, l.Date, l.Amount, l.Description)).ToArray(),
                request.DryRun, context.RequestAborted);
            return Results.Ok(report);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceReceivablesRecord);

        // MISA AMIS import files: customers, sales (shipped company orders) and receipts, as CSV.
        commerce.MapGet("/admin/accounting/export/{kind}", async (string kind, HttpContext context, DateTimeOffset? from, DateTimeOffset? to) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (!CommerceAccountingExport.Kinds.Contains(kind)) return Problem(StatusCodes.Status404NotFound, "unknown_export");
            var end = to ?? DateTimeOffset.UtcNow;
            var start = from ?? end.AddDays(-31);
            if (start >= end || end - start > TimeSpan.FromDays(366))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["The period must be positive and at most one year."] });
            if (context.RequestServices.GetService<CommerceAccountingExport>() is not { } export) return Problem(StatusCodes.Status503ServiceUnavailable, "export_needs_database");
            var csv = await export.ExportAsync(tenantKey, kind, start, end, context.RequestAborted);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8",
                $"misa-{kind}-{start:yyyyMMdd}-{end:yyyyMMdd}.csv");
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapGet("/admin/credit-reviews", async (HttpContext context, ICommerceOrderPersistence orders) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var recent = await orders.GetOrdersScopedPageAsync(tenantKey, CommerceRecordScope.Everything, 0, 500, context.RequestAborted);
            var store = context.RequestServices.GetService<CommerceReceivablesStore>();
            var items = new List<object>();
            foreach (var order in recent.Where(o => o.Status == "credit_review"))
            {
                var position = store is not null && order.OrganizationId is { } organizationId
                    ? await store.PositionAsync(tenantKey, organizationId, context.RequestAborted)
                    : null;
                items.Add(new { order.Id, order.OrganizationId, order.BuyerUserId, order.TotalAmount, order.Currency, order.CreatedAt, poNumber = order.Purchase?.PoNumber ?? "", position });
            }
            return Results.Ok(new { items });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/admin/orders/{orderId:guid}/credit-review", async (Guid orderId, HttpContext context, CreditReviewRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var decision = (request.Decision ?? "").Trim().ToLowerInvariant();
            var reason = (request.Reason ?? "").Trim();
            if (decision is not ("approve" or "refuse") || reason.Length is 0 or > 500)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["decision"] = ["Decision must be approve or refuse, with a reason (at most 500 characters)."] });
            if (context.RequestServices.GetService<ICommerceOrderApprovalPersistence>() is not PostgresCommerceOrderApprovalPersistence approvals)
                return Problem(StatusCodes.Status503ServiceUnavailable, "credit_needs_database");
            var order = await approvals.DecideCreditReviewAsync(orderId, tenantKey, decision == "approve", reason, DateTimeOffset.UtcNow, context.RequestAborted);
            return order is null ? Problem(StatusCodes.Status409Conflict, "order_not_in_credit_review") : Results.Ok(new { order.Id, order.Status });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCreditApprove);
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
