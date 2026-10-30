using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Web.Api.Infrastructure;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class CsvExportResponseAttribute : Attribute
{
}

internal sealed class CsvExportOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.GetCustomAttributes(typeof(CsvExportResponseAttribute), inherit: true).Length == 0)
        {
            return;
        }

        if (operation.Responses is null ||
            !operation.Responses.TryGetValue("200", out IOpenApiResponse? response) ||
            response is not OpenApiResponse success)
        {
            return;
        }

        success.Description = "CSV file";
        success.Content ??= new Dictionary<string, OpenApiMediaType>();
        success.Headers ??= new Dictionary<string, IOpenApiHeader>();
        success.Content.Clear();
        success.Content["text/csv"] = new OpenApiMediaType
        {
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" }
        };
        success.Headers["X-Export-Row-Limit"] = new OpenApiHeader
        {
            Description = "Maximum rows allowed for the export.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" }
        };
        success.Headers["X-Export-Total-Rows"] = new OpenApiHeader
        {
            Description = "Total rows matching the filters before export.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" }
        };
        success.Headers["X-Export-Row-Count"] = new OpenApiHeader
        {
            Description = "Rows included in the CSV file.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" }
        };
        success.Headers["Content-Disposition"] = new OpenApiHeader
        {
            Description = "Attachment filename for the CSV file.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        };
    }
}
