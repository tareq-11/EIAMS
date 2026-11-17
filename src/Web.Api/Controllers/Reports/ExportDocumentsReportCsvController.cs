using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Reports.Csv;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Reports;

[ApiController]
[Route("reports/documents")]
[Tags(Tags.Reports)]
public sealed class ExportDocumentsReportCsvController(
    IQueryHandler<ExportDocumentsReportCsvQuery, CsvReportExportResult> handler) : ControllerBase
{
    /// <remarks>Optional page/pageSize query parameters are ignored: this endpoint exports the entire filtered result.</remarks>
    [HttpGet("export")]
    [HasPermission(PermissionCodes.Reports.View)]
    [EnableRateLimiting(RateLimitingPolicies.Reporting)]
    [CsvExportResponse]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IResult> Handle(
        [FromQuery] Guid? warehouseId,
        [FromQuery] DocumentType? documentType,
        [FromQuery] DocumentStatus? status,
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] string? format,
        CancellationToken cancellationToken)
    {
        if (format is not null && !string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return CsvExportHttpResult.Create(HttpContext, Result.Failure<CsvReportExportResult>(
                Error.Problem("Reports.ExportFormatInvalid", "The requested export format is not supported.")), format);
        }

        Result<CsvReportExportResult> result = await handler.Handle(
            new ExportDocumentsReportCsvQuery(warehouseId, documentType, status, fromUtc, toUtc), cancellationToken);
        return CsvExportHttpResult.Create(HttpContext, result, format);
    }
}
