using SharedKernel;

namespace Domain.AuditLogs;

public static class AuditLogEntryErrors
{
    public static readonly Error IdentityRequired = Error.Problem("AuditLogs.AuditLogEntryIdentityRequired", "مطلوب معرّف إدخال سجل التدقيق ومعرّف سجل التدقيق.");
    public static readonly Error FieldNameInvalid = Error.Problem("AuditLogs.FieldNameInvalid", "يجب أن يكون اسم الحقل بصيغة snake_case صغيرة غير فارغة ولا يتجاوز 100 حرف.");
    public static readonly Error FieldChangeRequired = Error.Problem("AuditLogs.FieldChangeRequired", "مطلوب القيمة القديمة أو القيمة الجديدة على الأقل.");
    public static readonly Error NoChangePair = Error.Conflict("AuditLogs.NoChangePair", "يجب أن تختلف القيمة القديمة عن القيمة الجديدة عند تقديمهما معاً.");
}
