using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using Domain.Common;

namespace Application.StockMovements.GetList;

public sealed record GetStockMovementsQuery(
    Guid? WarehouseId,
    Guid? MaterialId,
    Guid? DocumentId,
    MovementType? MovementType,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    string? Search,
    int Page,
    int PageSize,
    StockMovementSortField? SortBy = null,
    SortDirection? SortDirection = null) : IQuery<PagedResult<StockMovementResponse>>;