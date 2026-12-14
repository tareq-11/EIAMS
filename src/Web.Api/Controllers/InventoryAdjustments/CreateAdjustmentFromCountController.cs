using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryAdjustments.CreateFromCount;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryAdjustments;

[ApiController]
[Route("inventory-counts/{countId:guid}/adjustment")]
[Tags(Tags.InventoryCounts)]
public sealed class CreateAdjustmentFromCountController(ICommandHandler<CreateAdjustmentFromCountCommand, Guid> handler) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ApiResponse<ResourceIdResponse>>(StatusCodes.Status201Created)]
    [HasPermission(PermissionCodes.WarehouseDocuments.Create)]
    /// <param name="idempotencyKey">GUID key, retained for 24 hours. Optional (honored when present) until WarehouseDocuments:Idempotency:RequireKey is enabled; malformed or empty GUIDs are rejected.</param>
    public async Task<IResult> Handle(
        Guid countId,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        CancellationToken cancellationToken)
    {
        Result<Guid> result = await handler.Handle(new CreateAdjustmentFromCountCommand(countId, idempotencyKey), cancellationToken);
        return result.ToCreatedApiResponse(HttpContext, id => $"/api/v1/adjustments/{id}");
    }
}
