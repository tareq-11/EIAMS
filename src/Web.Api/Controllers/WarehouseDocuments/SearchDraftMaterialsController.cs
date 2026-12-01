using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Materials.GetList;
using Application.WarehouseDocuments.SearchDraftMaterials;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.WarehouseDocuments;

[ApiController]
[Route("warehouse-documents/{documentId:guid}/materials")]
[Tags(Tags.WarehouseDocuments)]
public sealed class SearchDraftMaterialsController(
    IQueryHandler<SearchDraftMaterialsQuery, PagedResult<MaterialResponse>> handler) : ControllerBase
{
    [HttpGet]
    [HasPermission(PermissionCodes.Materials.View)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<MaterialResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Handle(
        Guid documentId,
        [FromQuery] string? search,
        [FromQuery] PaginationQueryParameters pagination,
        CancellationToken cancellationToken)
    {
        Result<PagedResult<MaterialResponse>> result = await handler.Handle(
            new SearchDraftMaterialsQuery(documentId, pagination.Page, pagination.PageSize, search),
            cancellationToken);
        return result.ToPaginatedApiResponse(HttpContext);
    }
}
