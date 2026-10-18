using Application.Abstractions.Storage;
using Domain.DocumentAttachments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Web.Api.Infrastructure;

internal static class ApiProblemDetails
{
    private const string InvalidFormatMessage = "The submitted value has an invalid format.";

    /// <summary>
    /// F-07: when the multipart body exceeds Kestrel's
    /// <c>MaxRequestBodySize</c> (= MaxFileSizeInBytes + the 64 KiB multipart overhead), MVC's
    /// form value provider cannot read the form and records the failure as a keyless
    /// model-state error whose message carries the transport's English phrase
    /// ("Multipart body length limit … exceeded" / "Request body too large"). Application
    /// validators never emit those phrases, so such an entry is translated into the documented
    /// 413 DocumentAttachments.FileTooLarge envelope instead of a 400 REQUEST_VALIDATION_FAILED.
    /// </summary>
    private static readonly string[] BodyTooLargePhrases =
    [
        "Request body too large",
        "Multipart body length limit"
    ];

    internal static IActionResult CreateValidationResponse(ActionContext context)
    {
        KeyValuePair<string, ModelStateEntry?>[] invalidEntries = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToArray();

        if (invalidEntries.Any(entry => entry.Value!.Errors.Any(IsBodyTooLargeError)))
        {
            return CreateBodyTooLargeResponse(context);
        }

        bool hasJsonInputError = invalidEntries.Any(entry => IsJsonPath(entry.Key));

        var details = invalidEntries
            .Where(entry => !hasJsonInputError || !IsRequestParameter(entry.Key))
            .GroupBy(entry => NormalizeKey(entry.Key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group
                    .SelectMany(entry => entry.Value!.Errors)
                    .Select(SanitizeMessage)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);

        ApiErrorResponse response = ApiResults.CreateErrorResponse(
            context.HttpContext,
            "REQUEST_VALIDATION_FAILED",
            "One or more request values are invalid.",
            details);

        return new BadRequestObjectResult(response);
    }

    private static ObjectResult CreateBodyTooLargeResponse(ActionContext context)
    {
        long maxFileSizeInBytes = context.HttpContext.RequestServices
            .GetRequiredService<IOptions<AttachmentStorageOptions>>()
            .Value.MaxFileSizeInBytes;

        ApiErrorResponse response = ApiResults.CreateErrorResponse(
            context.HttpContext,
            DocumentAttachmentErrors.FileTooLargeCode,
            DocumentAttachmentErrors.FileTooLarge(maxFileSizeInBytes).Description,
            new { max_size_in_bytes = maxFileSizeInBytes });

        return new ObjectResult(response) { StatusCode = StatusCodes.Status413PayloadTooLarge };
    }

    private static bool IsBodyTooLargeError(ModelError error)
    {
        if (!string.IsNullOrEmpty(error.ErrorMessage) && ContainsBodyTooLargePhrase(error.ErrorMessage))
        {
            return true;
        }

        return error.Exception?.GetBaseException().Message is { } message &&
            ContainsBodyTooLargePhrase(message);
    }

    private static bool ContainsBodyTooLargePhrase(string message) =>
        BodyTooLargePhrases.Any(
            phrase => message.Contains(phrase, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeKey(string key)
    {
        if (key.Equals("$", StringComparison.Ordinal))
        {
            return "body";
        }

        return key.StartsWith("$.", StringComparison.Ordinal)
            ? key[2..]
            : key;
    }

    private static string SanitizeMessage(ModelError error)
    {
        if (error.Exception is not null || IsTechnicalMessage(error.ErrorMessage))
        {
            return InvalidFormatMessage;
        }

        return string.IsNullOrWhiteSpace(error.ErrorMessage)
            ? "The submitted value is invalid."
            : error.ErrorMessage;
    }

    private static bool IsJsonPath(string key) =>
        key.StartsWith('$');

    private static bool IsRequestParameter(string key) =>
        key.Equals("request", StringComparison.OrdinalIgnoreCase);

    private static bool IsTechnicalMessage(string message) =>
        message.Contains("could not be converted to", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("JSON deserialization", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("Path:", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("LineNumber:", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("BytePositionInLine:", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("System.", StringComparison.Ordinal) ||
        message.Contains("Domain.", StringComparison.Ordinal);
}
