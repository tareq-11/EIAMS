using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.InventoryBalances.GetMismatches;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryBalances;

[ApiController]
[Route("inventory/balances")]
[Tags(Tags.InventoryLedger)]
public sealed class GetInventoryBalanceMismatchesController(
    IQueryHandler<GetInventoryBalanceMismatchesQuery, InventoryBalanceMismatchPageResponse> handler)
    : ControllerBase
{
    [HttpGet("mismatches")]
    [HasPermission(PermissionCodes.Inventory.BalanceVerify)]
    [ProducesResponseType<ApiResponse<InventoryBalanceMismatchPageResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? warehouseId,
        [FromQuery] Guid? materialId,
        [FromQuery] PaginationQueryParameters pagination,
        CancellationToken cancellationToken)
    {
        Result<InventoryBalanceMismatchPageResponse> result = await handler.Handle(
            new GetInventoryBalanceMismatchesQuery(
                warehouseId, materialId, pagination.Page, pagination.PageSize),
            cancellationToken);
        if (result.IsFailure)
        {
            return CustomResults.Problem(result, HttpContext);
        }

        InventoryBalanceMismatchPageResponse page = result.Value;
        return ApiResults.Ok(
            HttpContext,
            page,
            new ApiPagination(
                page.Page,
                page.PageSize,
                page.TotalItems,
                page.TotalPages,
                HasPreviousPage: page.Page > 1,
                HasNextPage: page.Page < page.TotalPages,
                TotalCount: page.TotalItems));
    }
}
