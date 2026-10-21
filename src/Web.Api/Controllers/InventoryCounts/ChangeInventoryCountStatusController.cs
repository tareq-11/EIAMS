using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryCounts.ChangeStatus;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryCounts;

[ApiController]
[Route("inventory-counts/{countId:guid}/status")]
[Tags(Tags.InventoryCounts)]
public sealed class ChangeInventoryCountStatusController(ICommandHandler<ChangeInventoryCountStatusCommand> handler) : ControllerBase
{
    public sealed record RequestBody(
        [property: JsonRequired] InventoryCountStatus TargetStatus,
        [property: JsonRequired] int ExpectedRowVersion,
        string? Reason);

    [HttpPut]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [HasAnyPermission(
        PermissionCodes.InventoryCounts.Plan,
        PermissionCodes.InventoryCounts.Complete,
        PermissionCodes.InventoryCounts.Close,
        PermissionCodes.InventoryCounts.Abort)]
    public async Task<IResult> Handle(Guid countId, RequestBody request, CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(new ChangeInventoryCountStatusCommand(
            countId, request.TargetStatus, request.ExpectedRowVersion, request.Reason), cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
