using Domain.Common;
using SharedKernel;

namespace Domain.DocumentSequences;

public static class DocumentSequenceErrors
{
    public static Error SiteNotFound(Guid siteId) => Error.NotFound(
        "DocumentSequences.SiteNotFound",
        $"لم يتم العثور على الموقع بالمعرّف '{siteId}'",
        new { site_id = siteId });

    public static Error SiteInactive(Guid siteId) => Error.Problem(
        "DocumentSequences.SiteInactive",
        $"الموقع بالمعرّف '{siteId}' غير مفعّل ولا يمكنه استقبال مستندات مرقّمة.",
        new { site_id = siteId });

    public static Error ReferenceNumberTooLong(int maxLength) => Error.Problem(
        "DocumentSequences.ReferenceNumberTooLong",
        $"يتجاوز الرقم المرجعي المنشأ أقصى طول مسموح ({maxLength} حرفاً).",
        new { max_length = maxLength });

    public static Error SiteCodeContainsSeparator(string siteCode, string separator) => Error.Problem(
        "DocumentSequences.SiteCodeContainsSeparator",
        $"رمز الموقع '{siteCode}' يحتوي على فاصل الرقم المرجعي المُهيّأ '{separator}'.",
        new { site_code = siteCode, separator });

    public static Error InvalidDocumentType(DocumentType documentType) => Error.Problem(
        "DocumentSequences.InvalidDocumentType",
        $"قيمة نوع المستند '{documentType}' غير مدعومة للترقيم المرجعي.",
        new { document_type = documentType.ToString() });
}
