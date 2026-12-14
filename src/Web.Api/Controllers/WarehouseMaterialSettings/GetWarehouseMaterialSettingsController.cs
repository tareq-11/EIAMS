using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.WarehouseMaterialSettings.GetByWarehouse;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.WarehouseMaterialSettings;

[ApiController]
[Route("warehouses")]
[Tags(Tags.WarehouseMaterialSettings)]
public sealed class GetWarehouseMaterialSettingsController(
    IQueryHandler<GetWarehouseMaterialSettingsQuery, PagedResult<WarehouseMaterialSettingResponse>> handler)
    : ControllerBase
{
    [HttpGet("{warehouseId:guid}/material-settings")]
    [HasPermission(PermissionCodes.Warehouses.View)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<WarehouseMaterialSettingResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Handle(
        [FromRoute] Guid warehouseId,
        [FromQuery] PaginationQueryParameters pagination,
        [FromQuery] string? search,
        [FromQuery] bool? isActive,
        CancellationToken cancellationToken)
    {
        var query = new GetWarehouseMaterialSettingsQuery(
            warehouseId,
            pagination.Page,
            pagination.PageSize,
            search,
            isActive);

        Result<PagedResult<WarehouseMaterialSettingResponse>> result = await handler.Handle(
            query,
            cancellationToken);

        return result.ToPaginatedApiResponse(HttpContext);
    }
}
