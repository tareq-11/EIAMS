using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Abstractions.Sorting;
using Application.Reports.Csv;
using Application.StockMovements.GetList;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.StockMovements;

[ApiController]
[Route("inventory/movements")]
[Tags(Tags.InventoryLedger)]
public sealed class ExportStockMovementsCsvController(
    IQueryHandler<ExportStockMovementsCsvQuery, CsvReportExportResult> handler) : ControllerBase
{
    /// <remarks>Optional page/pageSize query parameters are ignored: this endpoint exports the entire filtered result.</remarks>
    [HttpGet("export")]
    [HasPermission(PermissionCodes.Inventory.View)]
    [EnableRateLimiting(RateLimitingPolicies.Reporting)]
    [CsvExportResponse]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? warehouseId,
        [FromQuery] Guid? materialId,
        [FromQuery] Guid? documentId,
        [FromQuery] MovementType? movementType,
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] string? search,
        [FromQuery] string? sortBy,
        [FromQuery] string? sortDirection,
        [FromQuery] string? format,
        CancellationToken cancellationToken)
    {
        if (format is not null && !string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return CsvExportHttpResult.Create(HttpContext, Result.Failure<CsvReportExportResult>(
                Error.Problem("Reports.ExportFormatInvalid", "The requested export format is not supported.")), format);
        }

        var parsedSortBy = SortValue<StockMovementSortField>.FromQuery(sortBy);
        var parsedSortDirection = SortValue<SortDirection>.FromQuery(sortDirection);
        if (parsedSortBy.IsMalformed || parsedSortDirection.IsMalformed)
        {
            return CustomResults.Problem(Result.Failure(new ValidationError([
                Error.Problem("SortBy", "SortBy or SortDirection is not a supported contract value.")
            ])), HttpContext);
        }

        Result<CsvReportExportResult> result = await handler.Handle(
            new ExportStockMovementsCsvQuery(
                warehouseId, materialId, documentId, movementType, fromUtc, toUtc, search,
                parsedSortBy.Value, parsedSortDirection.Value),
            cancellationToken);
        return CsvExportHttpResult.Create(HttpContext, result, format);
    }
}
