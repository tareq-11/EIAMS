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

    /// <summary>
    /// The count bodies are tiny, so the filter inspects at most this many bytes and refuses a
    /// bigger body instead of materialising it. The model's own body limit is unchanged.
    /// </summary>
    private const int MaxInspectedBodyBytes = 1024 * 1024;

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
        // Only an explicitly EMPTY body is skipped. The body is read whatever the content
        // type is and whatever the Content-Length says, so an unknown key can never slip
        // through a non-JSON content type or a chunked (length-less) request.
        if (request.ContentLength == 0)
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

        BodyInspection inspection = await InspectBodyAsync(context, bodyParameter.ParameterType);
        if (inspection.TooLarge)
        {
            context.Result = new BadRequestObjectResult(
                ApiResults.CreateErrorResponse(
                    context.HttpContext,
                    "REQUEST_VALIDATION_FAILED",
                    "One or more request values are invalid.",
                    new Dictionary<string, string[]>
                    {
                        ["body"] = [$"The request body exceeds the {MaxInspectedBodyBytes / 1024} KiB that can be validated."]
                    }));
            return;
        }

        if (inspection.UnknownKeys.Length == 0)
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
                    ["body"] = inspection.UnknownKeys
                        .Select(name => $"The JSON property '{name}' is not recognized by this request.")
                        .ToArray(),
                }));
    }

    private static async Task<BodyInspection> InspectBodyAsync(
        ResourceExecutingContext context,
        Type bodyType)
    {
        HttpRequest request = context.HttpContext.Request;
        request.EnableBuffering();
        request.Body.Position = 0;

        byte[] payload;
        int length;
        bool tooLarge;
        try
        {
            (payload, length, tooLarge) = await ReadBoundedAsync(request, context.HttpContext.RequestAborted);
        }
        catch (Exception exception) when (exception is IOException
            or OperationCanceledException
            or ObjectDisposedException
            or InvalidDataException
            or NotSupportedException)
        {
            // A failed read must not escape the filter: the model binder answers the body.
            return new BodyInspection([], false);
        }
        finally
        {
            // The model binder must still see the untouched body, whether the read or the
            // parse failed: a malformed body must not be reported as a MISSING body.
            try
            {
                request.Body.Position = 0;
            }
            catch (ObjectDisposedException)
            {
                // The request is already gone; there is no stream left to rewind.
            }
        }

        if (tooLarge)
        {
            return new BodyInspection([], true);
        }

        if (length == 0)
        {
            return new BodyInspection([], false);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(new ReadOnlyMemory<byte>(payload, 0, length));
        }
        catch (JsonException)
        {
            // A malformed body is the model binder's business; it answers 400.
            return new BodyInspection([], false);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new BodyInspection([], false);
            }

            var allowed = bodyType
                .GetProperties()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            string[] unknown = document.RootElement
                .EnumerateObject()
                .Select(property => property.Name)
                .Where(name => !allowed.Contains(name))
                .ToArray();

            return new BodyInspection(unknown, false);
        }
    }

    /// <summary>
    /// Reads at most the cap plus one byte, so a body above the cap is refused instead of
    /// being materialised. A known Content-Length is refused without reading a byte.
    /// </summary>
    private static async Task<(byte[] Payload, int Length, bool TooLarge)> ReadBoundedAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength is long contentLength && contentLength > MaxInspectedBodyBytes)
        {
            return ([], 0, true);
        }

        int capacity = request.ContentLength is long knownLength
            ? (int)knownLength + 1
            : MaxInspectedBodyBytes + 1;
        byte[] buffer = new byte[capacity];
        int read = 0;
        while (read < buffer.Length)
        {
            int chunk = await request.Body.ReadAsync(buffer.AsMemory(read, buffer.Length - read), cancellationToken);
            if (chunk == 0)
            {
                break;
            }

            read += chunk;
        }

        return read > MaxInspectedBodyBytes
            ? ([], 0, true)
            : (buffer, read, false);
    }

    private static bool IsCountEndpoint(string? controllerNamespace) =>
        string.Equals(controllerNamespace, CountControllerNamespace, StringComparison.Ordinal);

    private sealed record BodyInspection(string[] UnknownKeys, bool TooLarge);
}
