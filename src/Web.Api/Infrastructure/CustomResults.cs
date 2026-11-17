using Domain.DocumentAttachments;
using SharedKernel;

namespace Web.Api.Infrastructure;

public static class CustomResults
{
    public static IResult Problem(Result result, HttpContext context)
    {
        if (result.IsSuccess)
        {
            throw new InvalidOperationException();
        }

        object? details = result.Error is ValidationError validationError
            ? new { errors = validationError.Errors }
            : result.Error.Details;

        return ApiResults.Error(
            context,
            GetStatusCode(result.Error),
            result.Error.Code,
            result.Error.Description,
            details);
    }

    private static int GetStatusCode(Error error) =>
        error.Type switch
        {
            ErrorType.Validation or ErrorType.Problem => ProblemStatusCode(error.Code),
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError
        };

    /// <summary>
    /// D-ATT-01 requires the attachment upload validation outcomes to carry distinct HTTP
    /// statuses even though they share <see cref="ErrorType.Problem"/> (413 for size, 415 for
    /// media type, 422 for empty/invalid content); every other problem stays 400. The mapping
    /// is keyed on the stable dotted code so the wire code and the status are pinned together
    /// by the same constant. <see cref="DocumentAttachmentErrors.NotEditable"/> is a
    /// <see cref="ErrorType.Conflict"/> and therefore already answers 409.
    /// </summary>
    private static int ProblemStatusCode(string errorCode) =>
        errorCode switch
        {
            DocumentAttachmentErrors.FileTooLargeCode => StatusCodes.Status413PayloadTooLarge,
            DocumentAttachmentErrors.MimeTypeNotAllowedCode => StatusCodes.Status415UnsupportedMediaType,
            DocumentAttachmentErrors.FileEmptyCode or DocumentAttachmentErrors.FileSignatureMismatchCode =>
                StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status400BadRequest
        };
}
