using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryCounts.ChangeStatus;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryCounts;

[ApiController]
[Route("inventory-counts/{countId:guid}/cancel")]
[Tags(Tags.InventoryCounts)]
public sealed class CancelInventoryCountController(
    ICommandHandler<ChangeInventoryCountStatusCommand> handler) : ControllerBase
{
    // A4 (RESOLUTION-011): a count abort requires count.abort (not close) plus a mandatory
    // non-blank reason of at most 500 characters, which is persisted for the audit trail.
    public sealed record RequestBody(
        [property: JsonRequired] int ExpectedRowVersion,
        [property: JsonRequired] string Reason);

    [HttpPost]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.InventoryCounts.Abort)]
    public async Task<IResult> Handle(Guid countId, RequestBody request, CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(new ChangeInventoryCountStatusCommand(
            countId, InventoryCountStatus.Aborted, request.ExpectedRowVersion, request.Reason), cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
