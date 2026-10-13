using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;

namespace Application.InventoryBalances.GetList;

public sealed record GetInventoryBalancesQuery(
    Guid? WarehouseId,
    Guid? MaterialId,
    string? Search,
    int Page,
    int PageSize,
    InventoryBalanceSortField? SortBy,
    SortDirection? SortDirection,
    LowStockState? LowStockState) : IQuery<PagedResult<InventoryBalanceResponse>>;