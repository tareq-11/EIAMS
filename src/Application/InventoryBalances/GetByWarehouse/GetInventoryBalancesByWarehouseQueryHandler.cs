using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.InventoryBalances.GetList;
using Domain.Common;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryBalances.GetByWarehouse;

internal sealed class GetInventoryBalancesByWarehouseQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryBalancesByWarehouseQuery, PagedResult<InventoryBalanceResponse>>
{
    public async Task<Result<PagedResult<InventoryBalanceResponse>>> Handle(
        GetInventoryBalancesByWarehouseQuery query,
        CancellationToken cancellationToken)
    {
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Inventory.View,
            ScopeType.Warehouse,
            query.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<PagedResult<InventoryBalanceResponse>>(WarehouseErrors.NotFound(query.WarehouseId));
        }

        if (!await context.Warehouses.AsNoTracking().AnyAsync(w => w.Id == query.WarehouseId, cancellationToken))
        {
            return Result.Failure<PagedResult<InventoryBalanceResponse>>(WarehouseErrors.NotFound(query.WarehouseId));
        }

        // The warehouse list is the global balance read model scoped to one warehouse, so a row here
        // can never differ from the same row in GET /inventory/balances. The scope check above already
        // proved access to this warehouse.
        IQueryable<InventoryBalanceReadRow> source = InventoryBalanceQuerySupport.Build(
            context,
            hasEnterpriseAccess: true,
            allowedWarehouseIds: [],
            warehouseId: query.WarehouseId);

        int totalItems = await source.CountAsync(cancellationToken);
        int offset = checked((query.Page - 1) * query.PageSize);
        List<InventoryBalanceResponse> items = await InventoryBalanceQuerySupport
            .Order(source, sortBy: null, sortDirection: null)
            .Skip(offset)
            .Take(query.PageSize)
            .Select(row => row.ToResponse())
            .ToListAsync(cancellationToken);

        return new PagedResult<InventoryBalanceResponse>(items, query.Page, query.PageSize, totalItems);
    }
}
