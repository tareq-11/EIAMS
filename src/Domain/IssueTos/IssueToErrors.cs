using Domain.Common;
using SharedKernel;

namespace Domain.IssueTos;

public static class IssueToErrors
{
    public static Error Required(Guid documentId) => Error.Problem(
        "IssueTos.Required",
        "معلومات مستلم الصرف مطلوبة قبل إرسال المستند أو ترحيله.",
        new { document_id = documentId });

    public static Error WrongDocumentType(Guid documentId) => Error.Problem(
        "IssueTos.WrongDocumentType",
        "لا يمكن إرفاق معلومات مستلم الصرف إلا بمستند صرف.",
        new { document_id = documentId });

    public static Error RecipientNotFound(PartyType recipientType, Guid recipientId) => Error.Problem(
        "IssueTos.RecipientNotFound",
        "متلقي الصرف المحدد غير موجود.",
        new { recipient_type = recipientType.ToString(), recipient_id = recipientId });

    public static Error RecipientInactive(PartyType recipientType, Guid recipientId) => Error.Problem(
        "IssueTos.RecipientInactive",
        "متلقي الصرف المحدد غير مفعّل.",
        new { recipient_type = recipientType.ToString(), recipient_id = recipientId });

    public static readonly Error RecipientTypeInvalid = Error.Problem(
        "IssueTos.RecipientTypeInvalid",
        "يجب أن تكون قيمة نوع المستلم معروفة.");

    public static readonly Error RecipientRequired = Error.Problem(
        "IssueTos.RecipientRequired",
        "معرّف المستلم مطلوب.");

    public static readonly Error IssueReasonInvalid = Error.Problem(
        "IssueTos.IssueReasonInvalid",
        "سبب الصرف مطلوب ولا يمكن أن يتجاوز 200 حرف.");
}
