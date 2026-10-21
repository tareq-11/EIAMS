using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.InventoryCounts;
using Domain.Common;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryCounts.GetList;

internal sealed class GetInventoryCountsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryCountsQuery, PagedResult<InventoryCountResponse>>
{
    public async Task<Result<PagedResult<InventoryCountResponse>>> Handle(
        GetInventoryCountsQuery query,
        CancellationToken cancellationToken)
    {
        WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
            userContext.UserId,
            PermissionCodes.InventoryCounts.View,
            cancellationToken);

        IQueryable<InventoryCount> counts = context.InventoryCounts.AsNoTracking();
        if (query.WarehouseId is { } warehouseId)
        {
            // With an explicit warehouseId the existing scoped behaviour is unchanged: callers
            // outside that warehouse's view scope get existence masking (404).
            bool authorized = access.HasEnterpriseAccess || access.WarehouseIds.Contains(warehouseId);
            if (!authorized || !await context.Warehouses.AsNoTracking()
                    .AnyAsync(item => item.Id == warehouseId, cancellationToken))
            {
                return Result.Failure<PagedResult<InventoryCountResponse>>(
                    WarehouseErrors.NotFound(warehouseId));
            }

            counts = counts.Where(item => item.WarehouseId == warehouseId);
        }
        else
        {
            // Omitted warehouseId: every warehouse in the caller's count.view scope.
            Guid[] warehouseIds = access.WarehouseIds.ToArray();
            counts = counts.Where(item => access.HasEnterpriseAccess || warehouseIds.Contains(item.WarehouseId));
        }

        // The ordering must happen on the entity: EF Core cannot translate an order-by over the
        // positional record projection (B12, live 500 on every GET /inventory-counts).
        PagedResult<InventoryCountResponse> result = await counts
            .Where(item => query.Status == null || item.Status == query.Status)
            .OrderByDescending(item => item.PlannedAtUtc)
            .ThenBy(item => item.Id)
            .ToPagedResultAsync(item => new InventoryCountResponse(
                item.Id,
                item.WarehouseId,
                item.CountType,
                item.ScopeType,
                item.FreezePolicy,
                item.Status,
                item.RowVersion,
                item.PlannedAtUtc,
                item.StartedAtUtc,
                item.CompletedAtUtc,
                item.ClosedAtUtc,
                item.AbortedAtUtc), query.Page, query.PageSize, cancellationToken);

        return result;
    }
}
