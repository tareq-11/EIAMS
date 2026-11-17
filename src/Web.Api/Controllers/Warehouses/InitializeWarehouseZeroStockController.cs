using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.WarehouseDocuments.Opening;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Warehouses;

/// <summary>
/// Records the explicit zero-stock initialization for a warehouse
/// (PRD §6.10, D-OPEN-02). Use only when the warehouse physically contains
/// no inventory at the approved cut-off date; the command writes the
/// canonical <c>WarehouseInitializationState</c> row with
/// <c>IsZeroStock = true</c> and produces no Opening document, no stock
/// movements, and no Asset records.
/// </summary>
/// <remarks>
/// Sibling of the read endpoint
/// <c>GET /api/v1/warehouses/{warehouseId}/initialization</c>; together they
/// let the UI render the per-warehouse initialization badge and the
/// "initialize empty" action without re-deriving state from the Opening
/// documents list. Requires <c>document.create</c> at Warehouse scope
/// (D-RBAC-02): this permission is not granted at Site or Enterprise scope,
/// so a Site/Enterprise-scoped Manager cannot invoke this command even by
/// direct API call.
/// </remarks>
[ApiController]
[Route("warehouses")]
[Tags(Tags.Warehouses)]
public sealed class InitializeWarehouseZeroStockController(
    ICommandHandler<ZeroStockInitializeWarehouseCommand, Guid> handler)
    : ControllerBase
{
    /// <summary>
    /// Request body for the zero-stock initialization. The cut-off date
    /// is mandatory; the warehouse id is carried on the route.
    /// </summary>
    public sealed record RequestBody(
        [property: JsonRequired] DateOnly AsOfDate);

    [HttpPost("{warehouseId:guid}/initialization")]
    [HasPermission(PermissionCodes.WarehouseDocuments.Create)]
    [ProducesResponseType<ApiResponse<ResourceIdResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IResult> Handle(
        Guid warehouseId,
        RequestBody request,
        CancellationToken cancellationToken)
    {
        var command = new ZeroStockInitializeWarehouseCommand(
            warehouseId,
            request.AsOfDate);

        Result<Guid> result = await handler.Handle(command, cancellationToken);

        // 201 Created with a Location header pointing at the read endpoint
        // the client will use to confirm the state. The state row id is
        // intentionally not exposed in the route — the warehouse is the
        // natural resource key (one initialization per warehouse, enforced
        // by `ix_warehouse_initialization_states_warehouse_id`).
        return result.ToCreatedApiResponse(
            HttpContext,
            _ => $"/api/v1/warehouses/{warehouseId}/initialization");
    }
}
