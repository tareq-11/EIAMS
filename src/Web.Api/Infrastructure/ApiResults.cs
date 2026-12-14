using System.Text;

namespace Web.Api.Infrastructure;

internal static class ApiResults
{
    internal static IResult Ok<T>(HttpContext context, T data, ApiPagination? pagination = null) =>
        Results.Ok(CreateSuccessResponse(context, data, pagination));

    internal static IResult Success(HttpContext context) =>
        Results.Ok(new ApiResponse<EmptyResponse>(
            Success: true,
            Data: null,
            Pagination: null,
            Meta: new ApiResponseMeta(
                ApiRequestContext.GetRequestId(context),
                DateTime.UtcNow)));

    internal static IResult Created<T>(HttpContext context, string location, T data) =>
        Results.Created(location, CreateSuccessResponse(context, data));

    internal static IResult Error(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        object? details = null) =>
        Results.Json(
            CreateErrorResponse(context, code, message, details),
            statusCode: statusCode);

    internal static IResult ErrorFromStatusCode(HttpContext context, int statusCode)
    {
        (string Code, string Message) error = statusCode switch
        {
            StatusCodes.Status400BadRequest => ("REQUEST_INVALID", "الطلب غير صالح. راجع القيم المقدمة ثم أعد المحاولة."),
            StatusCodes.Status401Unauthorized => ("AUTHENTICATION_REQUIRED", "انتهت الجلسة. يرجى تسجيل الدخول مجدداً."),
            StatusCodes.Status403Forbidden => ("AUTHORIZATION_FORBIDDEN", "لا تملك الصلاحية اللازمة لتنفيذ هذا الإجراء."),
            StatusCodes.Status404NotFound => ("RESOURCE_NOT_FOUND", "المورد أو مسار واجهة البرمجة المطلوب غير موجود."),
            StatusCodes.Status405MethodNotAllowed => ("METHOD_NOT_ALLOWED", "طريقة HTTP المستخدمة غير مسموحة لمسار واجهة البرمجة هذا."),
            StatusCodes.Status409Conflict => ("RESOURCE_CONFLICT", "يتعارض الطلب مع الحالة الحالية للمورد."),
            StatusCodes.Status413PayloadTooLarge => ("REQUEST_BODY_TOO_LARGE", "يتجاوز حجم جسم الطلب الحد الأقصى المكون."),
            StatusCodes.Status415UnsupportedMediaType => ("UNSUPPORTED_MEDIA_TYPE", "يستخدم جسم الطلب نوع محتوى غير مدعوم."),
            StatusCodes.Status422UnprocessableEntity => ("UNPROCESSABLE_ENTITY", "تعذر معالجة قيم الطلب."),
            StatusCodes.Status429TooManyRequests => ("RATE_LIMIT_EXCEEDED", "أُرسل عدد كبير جداً من الطلبات. انتظر ثم أعد المحاولة."),
            StatusCodes.Status500InternalServerError => ("SERVER_FAILURE", "حدث خطأ خادم غير متوقع."),
            StatusCodes.Status503ServiceUnavailable => ("SERVICE_UNAVAILABLE", "الخدمة غير متاحة مؤقتاً. أعد المحاولة لاحقاً."),
            StatusCodes.Status504GatewayTimeout => ("REQUEST_TIMEOUT", "استغرق الطلب وقتاً طويلاً جداً لإكماله. أعد المحاولة."),
            _ => ("REQUEST_FAILED", "تعذر إكمال الطلب.")
        };

        return Error(context, statusCode, error.Code, error.Message);
    }

    internal static ApiErrorResponse CreateErrorResponse(
        HttpContext context,
        string code,
        string message,
        object? details = null) =>
        new(
            Success: false,
            Error: new ApiError(
                NormalizeErrorCode(code),
                message,
                details ?? new Dictionary<string, object?>(),
                ApiRequestContext.GetRequestId(context)));

    private static ApiResponse<T> CreateSuccessResponse<T>(
        HttpContext context,
        T data,
        ApiPagination? pagination = null) =>
        new(
            Success: true,
            Data: data,
            Pagination: pagination,
            Meta: new ApiResponseMeta(
                ApiRequestContext.GetRequestId(context),
                DateTime.UtcNow));

    internal static string NormalizeErrorCode(string code)
    {
        var builder = new StringBuilder(code.Length + 8);

        for (int index = 0; index < code.Length; index++)
        {
            char character = code[index];

            if (!char.IsLetterOrDigit(character))
            {
                AppendSeparator(builder);
                continue;
            }

            if (char.IsUpper(character) && index > 0 && char.IsLower(code[index - 1]))
            {
                AppendSeparator(builder);
            }

            builder.Append(char.ToUpperInvariant(character));
        }

        return builder.ToString().Trim('_');
    }

    private static void AppendSeparator(StringBuilder builder)
    {
        if (builder.Length > 0 && builder[^1] != '_')
        {
            builder.Append('_');
        }
    }
}
