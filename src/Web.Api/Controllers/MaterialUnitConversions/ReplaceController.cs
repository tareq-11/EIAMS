using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.MaterialUnitConversions.Replace;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.MaterialUnitConversions;

[ApiController]
[Route("catalog/materials/{materialId:guid}/unit-conversions")]
[Tags(Tags.MaterialUnitConversions)]
public sealed class ReplaceController(
    ICommandHandler<ReplaceMaterialUnitConversionCommand, Guid> handler) : ControllerBase
{
    public sealed record RequestBody(
        [property: JsonRequired] decimal Factor,
        [property: JsonRequired] int ExpectedRowVersion);

    [HttpPost("{conversionId:guid}/replace")]
    [ProducesResponseType<ApiResponse<ResourceIdResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.Materials.Manage)]
    public async Task<IResult> Handle(
        Guid materialId,
        Guid conversionId,
        RequestBody request,
        CancellationToken cancellationToken)
    {
        Result<Guid> result = await handler.Handle(
            new ReplaceMaterialUnitConversionCommand(
                materialId, conversionId, request.Factor, request.ExpectedRowVersion),
            cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
