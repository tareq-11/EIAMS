using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.MaterialUnitConversions.Archive;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.MaterialUnitConversions;

[ApiController]
[Route("catalog/materials/{materialId:guid}/unit-conversions")]
[Tags(Tags.MaterialUnitConversions)]
public sealed class ArchiveController(
    ICommandHandler<ArchiveMaterialUnitConversionCommand> handler) : ControllerBase
{
    public sealed record RequestBody([property: JsonRequired] int ExpectedRowVersion);

    [HttpPost("{conversionId:guid}/archive")]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.Materials.Manage)]
    public async Task<IResult> Handle(
        Guid materialId,
        Guid conversionId,
        RequestBody request,
        CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(
            new ArchiveMaterialUnitConversionCommand(materialId, conversionId, request.ExpectedRowVersion),
            cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
