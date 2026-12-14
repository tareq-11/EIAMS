using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;

namespace Application.WarehouseMaterialSettings.GetByWarehouse;

public sealed record GetWarehouseMaterialSettingsQuery(
    Guid WarehouseId,
    int Page,
    int PageSize,
    string? Search = null,
    bool? IsActive = null)
    : IQuery<PagedResult<WarehouseMaterialSettingResponse>>;
