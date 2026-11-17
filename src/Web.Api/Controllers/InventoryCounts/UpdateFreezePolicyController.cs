using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryCounts.UpdateFreezePolicy;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryCounts;

[ApiController]
[Route("inventory-counts/{countId:guid}/freeze-policy")]
[Tags(Tags.InventoryCounts)]
public sealed class UpdateFreezePolicyController(ICommandHandler<UpdateFreezePolicyCommand> handler) : ControllerBase
{
    // A2: the freeze policy can be changed only while the count is Planned - the domain enforces
    // it; the reason rules are the same as planning (A1 / decision (f)).
    public sealed record RequestBody(
        [property: JsonRequired] FreezePolicy FreezePolicy,
        string? FreezePolicyReason,
        [property: JsonRequired] int ExpectedRowVersion);

    [HttpPut]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.InventoryCounts.Plan)]
    public async Task<IResult> Handle(Guid countId, RequestBody request, CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(new UpdateFreezePolicyCommand(
            countId, request.FreezePolicy, request.FreezePolicyReason, request.ExpectedRowVersion),
            cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
