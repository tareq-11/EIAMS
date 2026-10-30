using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.InventoryCounts;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryCounts.GetFreezeStatus;

internal sealed class GetInventoryFreezeStatusQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IInventoryFreezePolicyService freezePolicyService)
    : IQueryHandler<GetInventoryFreezeStatusQuery, InventoryFreezeStatusResponse>
{
    public async Task<Result<InventoryFreezeStatusResponse>> Handle(
        GetInventoryFreezeStatusQuery query,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.InventoryCounts.View, cancellationToken))
        {
            return Result.Failure<InventoryFreezeStatusResponse>(InventoryCountErrors.Forbidden);
        }

        if (!await scopeAuthorizationService.HasPermissionInScopeAsync(
                userContext.UserId,
                PermissionCodes.InventoryCounts.View,
                ScopeType.Warehouse,
                query.WarehouseId,
                cancellationToken))
        {
            return Result.Failure<InventoryFreezeStatusResponse>(
                WarehouseErrors.NotFound(query.WarehouseId));
        }

        bool warehouseExists = await context.Warehouses.AsNoTracking()
            .AnyAsync(warehouse => warehouse.Id == query.WarehouseId, cancellationToken);
        if (!warehouseExists)
        {
            return Result.Failure<InventoryFreezeStatusResponse>(WarehouseErrors.NotFound(query.WarehouseId));
        }

        InventoryFreezeEvaluation evaluation = await freezePolicyService.EvaluateProvisionalAsync(
            [query.WarehouseId],
            cancellationToken);

        // A8: an in-progress HardFreeze count blocks posting for the whole warehouse, so the
        // status endpoint must expose that directly instead of the old hard-coded false
        // (EvaluateProvisionalAsync never produces a blocking error on its own).
        return new InventoryFreezeStatusResponse(
            query.WarehouseId,
            evaluation.ActiveCounts.Any(count => count.FreezePolicy == FreezePolicy.HardFreeze),
            evaluation.IsProvisional,
            evaluation.Warnings.Any(warning => warning.Code == "InventoryCounts.SoftFreezeActive"),
            evaluation.ActiveCounts
                .Select(count => new ActiveInventoryFreezeResponse(count.CountId, count.FreezePolicy))
                .ToList());
    }
}
