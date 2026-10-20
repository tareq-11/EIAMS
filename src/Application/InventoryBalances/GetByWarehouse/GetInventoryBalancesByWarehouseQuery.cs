using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.InventoryBalances.GetList;

namespace Application.InventoryBalances.GetByWarehouse;

public sealed record GetInventoryBalancesByWarehouseQuery(Guid WarehouseId, int Page, int PageSize)
    : IQuery<PagedResult<InventoryBalanceResponse>>;
