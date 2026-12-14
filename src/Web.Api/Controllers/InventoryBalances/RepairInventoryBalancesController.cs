using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.Repair;
using Application.InventoryBalances.RepairBalances;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryBalances;

[ApiController]
[Route("inventory/balances")]
[Tags(Tags.InventoryLedger)]
public sealed class RepairInventoryBalancesController(
    ICommandHandler<RepairInventoryBalancesCommand, InventoryBalanceRepairResult> handler)
    : ControllerBase
{
    [HttpPost("repair")]
    [HasPermission(PermissionCodes.Inventory.BalanceRepair)]
    [ProducesResponseType<ApiResponse<InventoryBalanceRepairResult>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IResult> Handle(
        [FromBody] RepairInventoryBalancesCommand command,
        CancellationToken cancellationToken)
    {
        Result<InventoryBalanceRepairResult> result = await handler.Handle(command, cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
