using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Materials.GetList;
using Application.WarehouseDocuments.SearchCreationMaterials;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.WarehouseDocuments;

public sealed record RecheckCreationMaterialsRequest(
    [param: System.ComponentModel.DataAnnotations.Required] IReadOnlyList<Guid> MaterialIds);

[ApiController]
[Route("warehouse-documents/creation-materials/recheck")]
[Tags(Tags.WarehouseDocuments)]
public sealed class RecheckCreationMaterialsController(
    IQueryHandler<RecheckCreationMaterialsQuery, IReadOnlyList<MaterialResponse>> handler) : ControllerBase
{
    /// <summary>Recheck up to 100 selected ids; omitted ids are no longer eligible in this context.</summary>
    [HttpPost]
    [HasPermission(PermissionCodes.WarehouseDocuments.Create)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<MaterialResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    public async Task<IResult> Recheck(
        [FromQuery, BindRequired] Guid warehouseId,
        [FromQuery, BindRequired] DocumentType documentType,
        [FromQuery, BindRequired] WarehouseDocumentCreationFlow creationFlow,
        [FromBody] RecheckCreationMaterialsRequest request,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<MaterialResponse>> result = await handler.Handle(
            new RecheckCreationMaterialsQuery(warehouseId, documentType, creationFlow, request.MaterialIds), cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
