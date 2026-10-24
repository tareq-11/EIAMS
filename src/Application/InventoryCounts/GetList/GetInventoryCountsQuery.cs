using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.Common;

namespace Application.InventoryCounts.GetList;

// A7: warehouseId is optional. Omitted, the listing covers every warehouse the caller may view
// (enterprise access => all warehouses; otherwise the caller's warehouse set), mirroring the
// other cross-warehouse list handlers (GetInventoryAdjustmentsQueryHandler and friends).
public sealed record GetInventoryCountsQuery(
    Guid? WarehouseId,
    InventoryCountStatus? Status,
    int Page,
    int PageSize) : IQuery<PagedResult<InventoryCountResponse>>;
