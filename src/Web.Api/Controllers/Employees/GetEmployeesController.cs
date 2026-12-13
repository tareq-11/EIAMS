using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using Application.Employees.GetList;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Employees;

[ApiController]
[Route("employees")]
[Tags(Tags.Employees)]
public sealed class GetEmployeesController(IQueryHandler<GetEmployeesQuery, PagedResult<EmployeeResponse>> handler)
    : ControllerBase
{
    [HttpGet]
    [HasPermission(PermissionCodes.Employees.View)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<EmployeeResponse>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? orgUnitId,
        [FromQuery] Guid? siteId,
        [FromQuery] Status? status,
        [FromQuery] string? search,
        [FromQuery] EmployeeSortField? sortBy,
        [FromQuery] SortDirection? sortDirection,
        [FromQuery] PaginationQueryParameters pagination,
        CancellationToken cancellationToken)
    {
        // MVC's default enum binder maps an ordinal such as ?sortBy=0 onto FullName (ordinal zero)
        // and accepts case variants, so the handler's FullName-only allowlist can never see them.
        // Reject any supplied value that is not the exact contract member name with the same
        // Employees.InvalidSortBy problem the handler uses for undefined enum values. Keeps the
        // parameter type (and therefore the OpenAPI contract) unchanged.
#pragma warning disable S6932 // The raw value is required: MVC maps ordinals onto the enum before the allowlist can see them.
        if (HttpContext.Request.Query.TryGetValue("sortBy", out StringValues rawSortBy) &&
            rawSortBy.Count > 0 &&
            !string.IsNullOrWhiteSpace(rawSortBy[0]) &&
            !string.Equals(rawSortBy[0], nameof(EmployeeSortField.FullName), StringComparison.Ordinal))
        {
            return ApiResults.Error(
                HttpContext,
                StatusCodes.Status400BadRequest,
                "Employees.InvalidSortBy",
                "sortBy is not a supported employee sort field.");
        }
#pragma warning restore S6932

        var query = new GetEmployeesQuery(
            orgUnitId,
            siteId,
            status,
            search,
            pagination.Page,
            pagination.PageSize,
            sortBy,
            sortDirection);

        Result<PagedResult<EmployeeResponse>> result = await handler.Handle(query, cancellationToken);

        return result.ToPaginatedApiResponse(HttpContext);
    }
}
