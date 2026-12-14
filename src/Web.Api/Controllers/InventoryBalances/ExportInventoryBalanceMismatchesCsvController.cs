using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.GetMismatches;
using Application.Reports.Csv;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryBalances;

[ApiController]
[Route("inventory/balances")]
[Tags(Tags.InventoryLedger)]
public sealed class ExportInventoryBalanceMismatchesCsvController(
    IQueryHandler<ExportInventoryBalanceMismatchesCsvQuery, CsvReportExportResult> handler)
    : ControllerBase
{
    [HttpGet("mismatches/export")]
    [HasPermission(PermissionCodes.Inventory.BalanceVerify)]
    [EnableRateLimiting(RateLimitingPolicies.Reporting)]
    [CsvExportResponse]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? warehouseId,
        [FromQuery] Guid? materialId,
        [FromQuery] string? format,
        CancellationToken cancellationToken)
    {
        Result<CsvReportExportResult> result = await handler.Handle(
            new ExportInventoryBalanceMismatchesCsvQuery(warehouseId, materialId),
            cancellationToken);
        return CsvExportHttpResult.Create(HttpContext, result, format);
    }
}
