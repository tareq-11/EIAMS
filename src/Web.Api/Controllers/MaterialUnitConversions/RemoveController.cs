using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.MaterialUnitConversions.Remove;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.MaterialUnitConversions;

[ApiController]
[Route("catalog/materials/{materialId:guid}/unit-conversions")]
[Tags(Tags.MaterialUnitConversions)]
public sealed class RemoveController(ICommandHandler<RemoveMaterialUnitConversionCommand> handler) : ControllerBase
{
    [HttpDelete("{conversionId:guid}")]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.Materials.Manage)]
    public async Task<IResult> Handle(
        Guid materialId,
        Guid conversionId,
        [FromQuery, BindRequired] int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var command = new RemoveMaterialUnitConversionCommand(materialId, conversionId, expectedRowVersion);

        Result result = await handler.Handle(command, cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}
