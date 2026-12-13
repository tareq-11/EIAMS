using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Materials.GetList;
using Application.WarehouseDocuments.SearchCreationMaterials;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.WarehouseDocuments;

[ApiController]
[Route("warehouse-documents/creation-materials")]
[Tags(Tags.WarehouseDocuments)]
public sealed class CreationMaterialsController(
    IQueryHandler<CreationMaterialSearchQuery, PagedResult<MaterialResponse>> searchHandler) : ControllerBase
{
    /// <summary>Search eligible materials for a new complete draft without creating a document.</summary>
    [HttpGet]
    [HasPermission(PermissionCodes.WarehouseDocuments.Create)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<MaterialResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Search(
        [FromQuery, BindRequired] Guid warehouseId,
        [FromQuery, BindRequired] DocumentType documentType,
        [FromQuery, BindRequired] WarehouseDocumentCreationFlow creationFlow,
        [FromQuery] string? search,
        [FromQuery] PaginationQueryParameters pagination,
        CancellationToken cancellationToken)
    {
        Result<PagedResult<MaterialResponse>> result = await searchHandler.Handle(
            new CreationMaterialSearchQuery(warehouseId, documentType, creationFlow, pagination.Page, pagination.PageSize, search), cancellationToken);
        return result.ToPaginatedApiResponse(HttpContext);
    }

}
