using Application.Reports.Csv;
using SharedKernel;

namespace Web.Api.Infrastructure;

internal static class CsvExportHttpResult
{
    private static readonly string[] SupportedFormats = ["csv"];

    public static IResult Create(HttpContext context, Result<CsvReportExportResult> result, string? format)
    {
        if (format is not null && !string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return ApiResults.Error(
                context,
                StatusCodes.Status400BadRequest,
                "Reports.ExportFormatInvalid",
                "The requested export format is not supported.",
                new { format, supported = SupportedFormats });
        }

        if (result.IsFailure)
        {
            if (result.Error.Code == "Reports.ExportRowLimitExceeded")
            {
                return ApiResults.Error(
                    context,
                    StatusCodes.Status422UnprocessableEntity,
                    result.Error.Code,
                    result.Error.Description,
                    result.Error.Details);
            }

            return CustomResults.Problem(result, context);
        }

        context.Response.Headers["X-Export-Row-Limit"] = CsvReportExportLimits.MaximumRows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers["X-Export-Total-Rows"] = result.Value.TotalRows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers["X-Export-Row-Count"] = result.Value.TotalRows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        return Results.File(result.Value.Content, "text/csv; charset=utf-8", result.Value.FileName);
    }
}
