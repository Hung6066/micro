using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ServiceDefaults;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Application;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Persistence.Querying;
using His.Hope.Authorization;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Caching;
using StackExchange.Redis;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Builder;
using static ManufacturingEndpointHelpers;

internal static class ProductionEndpoints
{
    public static RouteGroupBuilder MapProductionEndpoints(this RouteGroupBuilder api)
    {
                
                api.MapGet("/transformations", (string? tenantKey, string? processStep, int? limit, int? page, HttpContext context, IManufacturingProductionStore store) =>
                {
                    if (!TryResolveTenant(context, tenantKey, out var scopedTenant)) return Results.Forbid();
                    return Results.Ok(store.GetTransformationSummaries(scopedTenant, processStep, limit ?? HisHopePaginationDefaults.DefaultPageSize, page ?? HisHopePaginationDefaults.FirstPage));
                });

                api.MapGet("/recipes", async (string? tenantKey, string? productSku, bool? active, int? limit, int? page, int? pageSize, string? q, HttpContext context, IManufacturingRecipeWorkflowStore store, IManufacturingListStore lists, CancellationToken cancellationToken) =>
                {
                    if (!TryResolveTenant(context, tenantKey, out var scopedTenant)) return Results.Forbid();
                    if (ManufacturingListHttp.IsLegacy(page, q)) return Results.Ok(store.GetRecipes(scopedTenant, productSku, active, limit ?? HisHopePaginationDefaults.DefaultPageSize, HisHopePaginationDefaults.FirstPage));
                    var query = ManufacturingListHttp.Query(page, pageSize, limit, q, HisHopePaginationDefaults.DefaultPageSize, HisHopePaginationDefaults.MaxPageSize);
                    return ManufacturingListHttp.Respond(await lists.ListRecipesAsync(scopedTenant, new RecipeListFilter(productSku, active), query, cancellationToken), query);
                });

                api.MapPost("/recipes", (CreateRecipeRequest request, HttpContext context, IManufacturingRecipeWorkflowStore store) =>
                {
                    if (string.IsNullOrWhiteSpace(request.TenantKey) || string.IsNullOrWhiteSpace(request.ProductSku) ||
                        request.Version <= 0 || string.IsNullOrWhiteSpace(request.ProcessStep) || string.IsNullOrWhiteSpace(request.OutputUom) ||
                        request.Components is null || request.Components.Count == 0 || request.Components.Any(x => string.IsNullOrWhiteSpace(x.IngredientSku) || string.IsNullOrWhiteSpace(x.Uom) || x.Quantity <= 0) ||
                        request.TargetYieldPercent <= 0 || request.TargetYieldPercent > 100)
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, ManufacturingErrorCodes.InvalidRecipe);
                    if (!TenantMatches(context, request.TenantKey)) return Results.Forbid();
                    try { return Results.Created("/api/v1/manufacturing/recipes", store.CreateRecipe(request)); }
                    catch (InvalidOperationException ex) when (ex.Message == "recipe_version_exists")
                    { return ManufacturingProblem(StatusCodes.Status409Conflict, ex.Message); }
                    catch (InvalidOperationException ex) when (ex.Message == ManufacturingErrorCodes.InvalidRecipeStatus)
                    { return ManufacturingProblem(StatusCodes.Status400BadRequest, ex.Message); }
                    catch (InvalidOperationException ex) when (ex.Message == ManufacturingErrorCodes.InvalidProductSpecification)
                    { return ManufacturingProblem(StatusCodes.Status400BadRequest, ex.Message); }
                });

                api.MapPost("/recipes/{recipeId:guid}/submit", (Guid recipeId, RecipeLifecycleRequest request, HttpContext context, IManufacturingRecipeWorkflowStore store) =>
                    ChangeRecipeLifecycle(recipeId, ManufacturingStatusCodes.Submitted, request, context, store));

                api.MapPost("/recipes/{recipeId:guid}/approve", (Guid recipeId, RecipeLifecycleRequest request, HttpContext context, IManufacturingRecipeWorkflowStore store) =>
                    ChangeRecipeLifecycle(recipeId, ManufacturingStatusCodes.Approved, request, context, store)).RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.RecipeApprove));

                api.MapPost("/recipes/{recipeId:guid}/retire", (Guid recipeId, RecipeLifecycleRequest request, HttpContext context, IManufacturingRecipeWorkflowStore store) =>
                    ChangeRecipeLifecycle(recipeId, "Retired", request, context, store));

                
                api.MapPost("/transformations", async (CreateTransformationRequest request, HttpContext context, IManufacturingProductionStore store) =>
                {
                    if (request.Inputs is null || request.Inputs.Count == 0 || request.OutputQuantity <= 0 ||
                        string.IsNullOrWhiteSpace(request.TenantKey) || string.IsNullOrWhiteSpace(request.OutputSku) ||
                        string.IsNullOrWhiteSpace(request.OutputUom))
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, ManufacturingErrorCodes.InvalidTransformation);
                    if (!TenantMatches(context, request.TenantKey)) return Results.Forbid();
                
                    var result = await store.CreateTransformationAsync(request, context.RequestAborted);
                    return result.Error is not null
                        ? (result.Error is ManufacturingErrorCodes.DuplicateInputLot or ManufacturingErrorCodes.InputLotNotReleased or "input_quantity_exceeds_available" or ManufacturingErrorCodes.ReservationNotFound or ManufacturingErrorCodes.ReservationMismatch or ManufacturingErrorCodes.ReservationUnavailable
                            ? ManufacturingProblem(StatusCodes.Status422UnprocessableEntity, result.Error!)
                            : ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error!))
                        : Results.Created($"/api/v1/manufacturing/transformations/{result.Transformation!.Id}", result.Transformation);
                });

                api.MapGet("/production-batches/{batchId:guid}/measurements", (Guid batchId, int? limit, HttpContext context, IManufacturingMlDataStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    return Results.Ok(store.GetOperationMeasurements(tenantKey, batchId, limit ?? 500));
                });

                api.MapPost("/production-batches/{batchId:guid}/measurements", (Guid batchId, RecordOperationMeasurementRequest request, HttpContext context, IManufacturingMlDataStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    if (request.ProductionBatchId != batchId) return ManufacturingProblem(StatusCodes.Status400BadRequest, "production_batch_mismatch");
                    var actor = context.User.Identity?.Name ?? "operator";
                    var result = store.RecordOperationMeasurement(tenantKey, actor, request);
                    return result.Error switch
                    {
                        ManufacturingErrorCodes.ProductionBatchNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        "invalid_operation_measurement" => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error!),
                        _ when result.Measurement is not null => Results.Created($"/api/v1/manufacturing/production-batches/{batchId}/measurements/{result.Measurement.Id}", result.Measurement),
                        _ => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error ?? "operation_measurement_failed")
                    };
                });

                api.MapGet("/production-batches/{batchId:guid}/cost", async (Guid batchId, HttpContext context, IManufacturingDashboardStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    var cost = await store.GetBatchCostAsync(batchId, tenantKey, context.RequestAborted);
                    return Results.Ok(cost);
                });

                api.MapPost("/production-batches/{batchId:guid}/cost", async (Guid batchId, CalculateBatchCostRequest request, HttpContext context, IManufacturingDashboardStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    var result = await store.CalculateBatchCostAsync(batchId, tenantKey, request, context.RequestAborted);
                    return result.Error switch
                    {
                        "invalid_batch_cost" => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error!),
                        ManufacturingErrorCodes.ProductionBatchNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        ManufacturingErrorCodes.TenantScopeDenied => Results.Forbid(),
                        _ => Results.Ok(result.Cost)
                    };
                }).RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.CostManage));

                api.MapGet("/production-orders", async (string? tenantKey, string? status, int? limit, int? page, int? pageSize, string? q, HttpContext context, IManufacturingProductionOrderStore store, IManufacturingListStore lists, CancellationToken cancellationToken) =>
                {
                    if (!TryResolveTenant(context, tenantKey, out var scopedTenant)) return Results.Forbid();
                    if (ManufacturingListHttp.IsLegacy(page, q)) return Results.Ok(store.GetOrders(scopedTenant, status, limit ?? 100));
                    var query = ManufacturingListHttp.Query(page, pageSize, limit, q, 100, HisHopePaginationDefaults.MaxPageSize);
                    return ManufacturingListHttp.Respond(await lists.ListProductionOrdersAsync(scopedTenant, new StatusListFilter(status), query, cancellationToken), query);
                });

                api.MapPost("/production-orders", async (CreateProductionOrderRequest request, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    if (string.IsNullOrWhiteSpace(request.OrderNumber) || string.IsNullOrWhiteSpace(request.ProductSku) || string.IsNullOrWhiteSpace(request.OutputUom) || request.RecipeId == Guid.Empty || request.TargetQuantity <= 0)
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, ManufacturingErrorCodes.InvalidProductionOrder);
                    var result = await store.CreateOrderAsync(tenantKey, request, context.RequestAborted);
                    return result.Error switch
                    {
                        ManufacturingErrorCodes.InvalidProductionOrder => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error!),
                        ManufacturingErrorCodes.ProductionOrderExists => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error!),
                        ManufacturingErrorCodes.RecipeNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        ManufacturingErrorCodes.RecipeUnavailable or ManufacturingErrorCodes.RecipeProductMismatch => ManufacturingProblem(StatusCodes.Status422UnprocessableEntity, result.Error!),
                        _ => Results.Created("/api/v1/manufacturing/production-orders", result.Order)
                    };
                });

                api.MapPost("/production-orders/{orderId:guid}/release", async (Guid orderId, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    var result = await store.ReleaseOrderAsync(tenantKey, orderId, context.RequestAborted);
                    return result.Error switch
                    {
                        ManufacturingErrorCodes.ProductionOrderNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        ManufacturingErrorCodes.TenantMismatch => Results.Forbid(),
                        _ => Results.Ok(result.Order)
                    };
                });

                api.MapPost("/production-orders/{orderId:guid}/cancel", async (Guid orderId, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context); if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid(); var result = await store.CancelOrderAsync(tenantKey, orderId, context.RequestAborted);
                    return result.Error switch { ManufacturingErrorCodes.ProductionOrderNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!), "production_order_not_cancellable" => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error!), _ => Results.Ok(result.Order) };
                });

                api.MapGet("/production-batches", async (string? tenantKey, string? status, int? limit, int? page, int? pageSize, string? q, HttpContext context, IManufacturingProductionOrderStore store, IManufacturingListStore lists, CancellationToken cancellationToken) =>
                {
                    if (!TryResolveTenant(context, tenantKey, out var scopedTenant)) return Results.Forbid();
                    if (ManufacturingListHttp.IsLegacy(page, q)) return Results.Ok(store.GetBatches(scopedTenant, status, limit ?? 100));
                    var query = ManufacturingListHttp.Query(page, pageSize, limit, q, 100, HisHopePaginationDefaults.MaxPageSize);
                    return ManufacturingListHttp.Respond(await lists.ListProductionBatchesAsync(scopedTenant, new StatusListFilter(status), query, cancellationToken), query);
                });

                api.MapPost("/production-batches", async (CreateProductionBatchRequest request, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    if (request.ProductionOrderId == Guid.Empty || string.IsNullOrWhiteSpace(request.BatchNumber) || request.PlannedQuantity is <= 0 ||
                        request.Inputs?.Any(x => x.LotId == Guid.Empty || x.ReservationId == Guid.Empty || x.Quantity <= 0) == true)
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, ManufacturingErrorCodes.InvalidProductionBatch);
                    var result = await store.CreateBatchAsync(tenantKey, request, context.RequestAborted);
                    return result.Error switch
                    {
                        ManufacturingErrorCodes.ProductionOrderNotFound or ManufacturingErrorCodes.MachineNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        ManufacturingErrorCodes.TenantMismatch => Results.Forbid(),
                        ManufacturingErrorCodes.InvalidProductionBatch or "production_order_not_released" or ManufacturingErrorCodes.MachineUnavailable or ManufacturingErrorCodes.InputLotNotReleased or ManufacturingErrorCodes.InputReservationUnavailable or ManufacturingErrorCodes.InputReservationMismatch => ManufacturingProblem(StatusCodes.Status422UnprocessableEntity, result.Error!),
                        ManufacturingErrorCodes.ProductionBatchExists => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error!),
                        _ => Results.Created("/api/v1/manufacturing/production-batches", result.Batch)
                    };
                });

                api.MapPost("/production-batches/{batchId:guid}/start", async (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) => await BatchStatusResult(batchId, ManufacturingStatusCodes.Started, context, store))
                    .RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.ProductionExecute));

                api.MapPost("/production-batches/{batchId:guid}/pause", async (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) => await BatchStatusResult(batchId, "Paused", context, store));

                api.MapPost("/production-batches/{batchId:guid}/resume", async (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) => await BatchStatusResult(batchId, ManufacturingStatusCodes.Started, context, store));

                api.MapPost("/production-batches/{batchId:guid}/complete", async (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) => await BatchStatusResult(batchId, ManufacturingStatusCodes.Completed, context, store));

                api.MapPost("/production-batches/{batchId:guid}/cancel", async (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context); if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid(); var result = await store.CancelBatchAsync(tenantKey, batchId, context.RequestAborted);
                    return result.Error switch { ManufacturingErrorCodes.ProductionBatchNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!), ManufacturingErrorCodes.ProductionBatchNotCancellable => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error!), _ => Results.Ok(result.Batch) };
                });

                api.MapGet("/production-batches/{batchId:guid}/status-history", (Guid batchId, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    return Results.Ok(store.GetBatchStatusHistory(tenantKey, batchId));
                });

                api.MapPost("/production-batches/{batchId:guid}/operations", async (Guid batchId, RecordOperationRequest request, HttpContext context, IManufacturingProductionOrderStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    if (request.Sequence < 0 || string.IsNullOrWhiteSpace(request.ProcessStep) || string.IsNullOrWhiteSpace(request.Operator) || request.InputQuantity <= 0 || request.OutputQuantity < 0)
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, "invalid_operation_measurement");
                    var result = await store.RecordOperationAsync(tenantKey, batchId, request, context.RequestAborted);
                    return result.Error switch
                    {
                        ManufacturingErrorCodes.ProductionBatchNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        ManufacturingErrorCodes.TenantMismatch => Results.Forbid(),
                        ManufacturingErrorCodes.BatchNotStarted or "invalid_operation_measurement" => ManufacturingProblem(StatusCodes.Status422UnprocessableEntity, result.Error!),
                        ManufacturingErrorCodes.OperationSequenceExists => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error!),
                        _ => Results.Created($"/api/v1/manufacturing/production-batches/{batchId}/operations", result.Operation)
                    };
                });

                api.MapPost("/production-batches/{batchId:guid}/operations/{operationId:guid}/loss-review", async (Guid batchId, Guid operationId, LossReviewRequest request, HttpContext context, IManufacturingRecipeWorkflowStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    var result = await store.ReviewLossAsync(tenantKey, batchId, operationId, request, context.RequestAborted);
                    return result.Error switch
                    {
                        "invalid_loss_review" => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error!),
                        ManufacturingErrorCodes.ProductionBatchNotFound or ManufacturingErrorCodes.OperationNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error!),
                        _ => Results.Ok(result.Review)
                    };
                });

        return api;
    }
}
