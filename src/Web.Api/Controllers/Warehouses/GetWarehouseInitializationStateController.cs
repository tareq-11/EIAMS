using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Warehouses.GetInitializationState;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Warehouses;

[ApiController]
[Route("warehouses")]
[Tags(Tags.Warehouses)]
public sealed class GetWarehouseInitializationStateController(
    IQueryHandler<GetWarehouseInitializationStateQuery, WarehouseInitializationStateResponse> handler)
    : ControllerBase
{
    [HttpGet("{warehouseId:guid}/initialization")]
    [HasPermission(PermissionCodes.Warehouses.View)]
    [ProducesResponseType<ApiResponse<WarehouseInitializationStateResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Handle(Guid warehouseId, CancellationToken cancellationToken)
    {
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}
