using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using Web.Api.Infrastructure;

namespace Web.Api.Filters;

/// <summary>
/// Rejects an UNKNOWN top-level key in a COUNT request body with the house's
/// validation envelope (400 REQUEST_VALIDATION_FAILED) instead of silently
/// dropping it.
///
/// Scope: the count endpoints only (the controllers in
/// `Web.Api.Controllers.InventoryCounts`). The count request bodies are closed
/// contracts, so a key the bound request type does not declare is a client
/// error. A repo-wide `UnmappedMemberHandling.Disallow` would change every
/// module's behaviour, which is deliberately out of scope here.
///
/// It runs as a RESOURCE filter, BEFORE model binding, because the request body
/// must still be unread: the allowed key set comes from the action's
/// `[FromBody]` parameter type, and the body is parsed here.
/// </summary>
public sealed class StrictCountRequestBodyFilter : IAsyncResourceFilter
{
    private const string CountControllerNamespace = "Web.Api.Controllers.InventoryCounts";

    public async Task OnResourceExecutionAsync(
        ResourceExecutingContext context,
        ResourceExecutionDelegate next)
    {
        Type? controllerType = (context.ActionDescriptor as ControllerActionDescriptor)?.ControllerTypeInfo?.AsType();
        if (controllerType is null || !IsCountEndpoint(controllerType.Namespace))
        {
            await next();
            return;
        }

        HttpRequest request = context.HttpContext.Request;
        if (request.ContentLength is null or 0 ||
            request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            await next();
            return;
        }

        ControllerParameterDescriptor? bodyParameter = context.ActionDescriptor.Parameters.OfType<ControllerParameterDescriptor>().FirstOrDefault(
            parameter => parameter.BindingInfo?.BindingSource?.Id == BindingSource.Body.Id);
        if (bodyParameter is null)
        {
            await next();
            return;
        }

        string[] unknown = await FindUnknownKeysAsync(context, bodyParameter.ParameterType);
        if (unknown.Length == 0)
        {
            await next();
            return;
        }

        context.Result = new BadRequestObjectResult(
            ApiResults.CreateErrorResponse(
                context.HttpContext,
                "REQUEST_VALIDATION_FAILED",
                "One or more request values are invalid.",
                new Dictionary<string, string[]>
                {
                    ["body"] = unknown
                        .Select(name => $"The JSON property '{name}' is not recognized by this request.")
                        .ToArray(),
                }));
    }

    private static async Task<string[]> FindUnknownKeysAsync(
        ResourceExecutingContext context,
        Type bodyType)
    {
        HttpRequest request = context.HttpContext.Request;
        request.EnableBuffering();
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(
                request.Body,
                cancellationToken: context.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            // A malformed body is the model binder's business; it answers 400.
            return [];
        }

        using (document)
        {
            request.Body.Position = 0;
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var allowed = bodyType
                .GetProperties()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return document.RootElement
                .EnumerateObject()
                .Select(property => property.Name)
                .Where(name => !allowed.Contains(name))
                .ToArray();
        }
    }

    private static bool IsCountEndpoint(string? controllerNamespace) =>
        string.Equals(controllerNamespace, CountControllerNamespace, StringComparison.Ordinal);
}
