using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.InventoryBalances;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryBalances.GetList;

internal sealed class GetInventoryBalancesQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryBalancesQuery, PagedResult<InventoryBalanceResponse>>
{
    public async Task<Result<PagedResult<InventoryBalanceResponse>>> Handle(
        GetInventoryBalancesQuery query,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Inventory.View, cancellationToken))
        {
            return Result.Failure<PagedResult<InventoryBalanceResponse>>(InventoryBalanceErrors.Forbidden);
        }

        WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
            userContext.UserId,
            PermissionCodes.Inventory.View,
            cancellationToken);

        IQueryable<InventoryBalanceReadRow> source = InventoryBalanceQuerySupport.Build(
            context,
            access.HasEnterpriseAccess,
            access.WarehouseIds.ToArray(),
            query.WarehouseId,
            query.MaterialId,
            query.Search,
            lowStockState: query.LowStockState);

        int totalItems = await source.CountAsync(cancellationToken);
        int offset = checked((query.Page - 1) * query.PageSize);
        List<InventoryBalanceResponse> items = await InventoryBalanceQuerySupport
            .Order(source, query.SortBy, query.SortDirection)
            .Skip(offset)
            .Take(query.PageSize)
            .Select(row => row.ToResponse())
            .ToListAsync(cancellationToken);

        return new PagedResult<InventoryBalanceResponse>(items, query.Page, query.PageSize, totalItems);
    }
}
