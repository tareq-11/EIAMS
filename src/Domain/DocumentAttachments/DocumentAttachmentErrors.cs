using SharedKernel;

namespace Domain.DocumentAttachments;

public static class DocumentAttachmentErrors
{
    /// <summary>
    /// Stable dotted codes for the upload-validation outcomes whose HTTP status is
    /// status-bearing (D-ATT-01): 413 for size, 415 for media type, 422 for
    /// empty/invalid content. The web error mapper keys its status mapping on these
    /// constants so the wire code and the status cannot drift apart.
    /// </summary>
    public const string FileTooLargeCode = "DocumentAttachments.FileTooLarge";

    public const string MimeTypeNotAllowedCode = "DocumentAttachments.MimeTypeNotAllowed";

    public const string FileEmptyCode = "DocumentAttachments.FileEmpty";

    public const string FileSignatureMismatchCode = "DocumentAttachments.FileSignatureMismatch";

    public static Error NotFound(Guid attachmentId) => Error.NotFound(
        "DocumentAttachments.NotFound",
        $"لم يتم العثور على مرفق المستند بالمعرّف '{attachmentId}'.",
        new { attachment_id = attachmentId });

    public static Error SignedOriginalAlreadyExists(Guid documentId) => Error.Conflict(
        "DocumentAttachments.SignedOriginalAlreadyExists",
        $"المستند بالمعرّف '{documentId}' لديه مرفق نسخة موقعة أصلية نشط مسبقاً.",
        new { document_id = documentId });

    public static Error AlreadyArchived(Guid attachmentId) => Error.Conflict(
        "DocumentAttachments.AlreadyArchived",
        $"مرفق المستند بالمعرّف '{attachmentId}' مؤرشف مسبقاً.",
        new { attachment_id = attachmentId });

    public static Error OnlySignedOriginalCanBeArchived(Guid attachmentId) => Error.Problem(
        "DocumentAttachments.OnlySignedOriginalCanBeArchived",
        "يمكن أرشفة مرفق SignedOriginal فقط أثناء الاستبدال.",
        new { attachment_id = attachmentId });

    public static Error InvalidReplacement(Guid attachmentId) => Error.Problem(
        "DocumentAttachments.InvalidReplacement",
        "لا يمكن لمرفق SignedOriginal أن يحل محل نفسه.",
        new { attachment_id = attachmentId });

    public static Error ArchivedCannotBeRemoved(Guid attachmentId) => Error.Conflict(
        "DocumentAttachments.ArchivedCannotBeRemoved",
        "المرفق الأصلي الموقّع المؤرشف غير قابل للتغيير ولا يمكن إزالته.",
        new { attachment_id = attachmentId });

    public static readonly Error FileEmpty = Error.Problem(
        FileEmptyCode,
        "الملف المحمّل فارغ.");

    public static Error FileTooLarge(long maxSizeInBytes) => Error.Problem(
        FileTooLargeCode,
        $"يتجاوز الملف المحمّل الحد الأقصى المسموح به البالغ {maxSizeInBytes} بايت.",
        new { max_size_in_bytes = maxSizeInBytes });

    public static Error MimeTypeNotAllowed(string mimeType) => Error.Problem(
        MimeTypeNotAllowedCode,
        $"نوع MIME '{mimeType}' غير مسموح لمرفقات المستندات.",
        new { mime_type = mimeType });

    public static readonly Error FileSignatureMismatch = Error.Problem(
        FileSignatureMismatchCode,
        "محتوى الملف لا يطابق نوع MIME المعلن له.");

    public static readonly Error MalwareScanRejected = Error.Problem(
        "DocumentAttachments.MalwareScanRejected",
        "تعذّر على المرفق اجتياز الفحص الأمني المطلوب.");

    public static readonly Error MalwareScannerUnavailable = Error.Unavailable(
        "DocumentAttachments.MalwareScannerUnavailable",
        "الفحص الأمني للمرفق غير متاح مؤقتاً.");

    public static readonly Error MalwareScanRequired = Error.Unavailable(
        "DocumentAttachments.MalwareScanRequired",
        "المرفق غير متاح حتى يجتاز الفحص الأمني المطلوب.");

    public static readonly Error NotEditable = Error.Conflict(
        "DocumentAttachments.NotEditable",
        "لا يمكن رفع المرفقات أو إزالتها إلا من مستند في حالة المسودة.");

    public static readonly Error StorageFailure = Error.Failure(
        "DocumentAttachments.StorageFailure",
        "تعذّر تخزين الملف.");

    public static readonly Error ContentNotFound = Error.NotFound(
        "DocumentAttachments.ContentNotFound",
        "تعذّر العثور على محتوى الملف المخزّن للمرفق.");
}
