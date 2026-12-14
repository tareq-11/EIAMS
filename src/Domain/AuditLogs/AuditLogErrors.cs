using SharedKernel;

namespace Domain.AuditLogs;

public static class AuditLogErrors
{
    public static Error NotFound(Guid auditLogId) => Error.NotFound(
        "AuditLogs.NotFound",
        "لم يتم العثور على سجل التدقيق.",
        new { audit_log_id = auditLogId });

    public static readonly Error FilterInvalid = Error.Problem(
        "AuditLogs.FilterInvalid",
        "واحد أو أكثر من عوامل تصفية سجل التدقيق غير صالحة.");

    public static readonly Error Unauthorized = Error.Forbidden(
        "AuditLogs.Unauthorized",
        "لا تملك صلاحية عرض سجلات التدقيق.");

    public static readonly Error NoScopeAssigned = Error.Forbidden(
        "AuditLogs.NoScopeAssigned",
        "ليس لدى المستخدم نطاق صلاحية نشط.");

    public static readonly Error OperationIdRequired = Error.Problem("AuditLogs.OperationIdRequired", "مطلوب معرّف سجل التدقيق ومعرّف العملية.");
    public static readonly Error EntityIdRequired = Error.Problem("AuditLogs.EntityIdRequired", "مطلوب معرّف كيان غير فارغ.");
    public static readonly Error EntityTypeInvalid = Error.Problem("AuditLogs.EntityTypeInvalid", "يجب أن يكون نوع الكيان اسماً قياسياً غير فارغ لا يتجاوز 100 حرف.");
    public static readonly Error AggregateTypeInvalid = Error.Problem("AuditLogs.AggregateTypeInvalid", "يجب أن يكون النوع المجمّع اسمًا قياسيًا غير فارغ يتكون من 100 حرف على الأكثر عند توفيره.");
    public static readonly Error UserIdInvalid = Error.Problem("AuditLogs.UserIdInvalid", "يجب أن يكون معرّف المستخدم قيمة معروفة غير فارغة عند توفيره.");
    public static readonly Error ActionInvalid = Error.Problem("AuditLogs.ActionInvalid", "يجب أن يكون الإجراء عضوًا غير فارغ في مفردات إجراءات التدقيق، وألا يتجاوز 50 حرفًا.");
    public static readonly Error RequestIdTooLong = Error.Problem("AuditLogs.RequestIdTooLong", "يجب ألا يتجاوز معرّف الطلب 64 حرفاً.", new { max_length = 64 });
    public static readonly Error CommandNameTooLong = Error.Problem("AuditLogs.CommandNameTooLong", "لا يمكن أن يتجاوز اسم الأمر 150 حرفًا.", new { max_length = 150 });
    public static readonly Error SummaryNotJsonObject = Error.Problem("AuditLogs.SummaryNotJsonObject", "يجب أن يكون الملخص كائن JSON أو null.");
    public static readonly Error SummaryTooLarge = Error.Problem("AuditLogs.SummaryTooLarge", "يجب ألا يتجاوز الملخص 16384 بايت UTF-8.", new { max_bytes = 16384 });
    public static readonly Error IpAddressTooLong = Error.Problem("AuditLogs.IpAddressTooLong", "لا يمكن أن يتجاوز عنوان IP قيمة 45 حرفاً.", new { max_length = 45 });
    public static readonly Error TimestampNotUtc = Error.Problem("AuditLogs.TimestampNotUtc", "يجب التعبير عن الطابع الزمني لتاريخ الإنشاء بتوقيت UTC.");
}
