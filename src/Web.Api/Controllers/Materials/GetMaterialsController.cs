using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Materials.GetList;
using Domain.Materials;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Materials;

[ApiController]
[Route("catalog/materials")]
[Tags(Tags.Materials)]
public sealed class GetMaterialsController(IQueryHandler<GetMaterialsQuery, PagedResult<MaterialResponse>> handler)
    : ControllerBase
{
    [HttpGet]
    [HasPermission(PermissionCodes.Materials.View)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<MaterialResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? familyId,
        [FromQuery] Guid? materialDomainId,
        [FromQuery] MaterialStatus? status,
        [FromQuery] string? search,
        [FromQuery] PaginationQueryParameters pagination,
        CancellationToken cancellationToken)
    {
        var query = new GetMaterialsQuery(
            familyId,
            materialDomainId,
            status,
            pagination.Page,
            pagination.PageSize,
            search);

        Result<PagedResult<MaterialResponse>> result = await handler.Handle(query, cancellationToken);

        return result.ToPaginatedApiResponse(HttpContext);
    }
}
