using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.GetById;
using Application.InventoryBalances.GetList;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryBalances;

[ApiController]
[Route("inventory/balances")]
[Tags(Tags.InventoryLedger)]
public sealed class GetInventoryBalanceByIdController(
    IQueryHandler<GetInventoryBalanceByIdQuery, InventoryBalanceResponse> handler) : ControllerBase
{
    [HttpGet("{balanceId:guid}")]
    [HasPermission(PermissionCodes.Inventory.View)]
    [ProducesResponseType<ApiResponse<InventoryBalanceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IResult> Handle(Guid balanceId, CancellationToken cancellationToken)
    {
        Result<InventoryBalanceResponse> result = await handler.Handle(
            new GetInventoryBalanceByIdQuery(balanceId),
            cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}