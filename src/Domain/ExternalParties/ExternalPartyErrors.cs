using SharedKernel;

namespace Domain.ExternalParties;

public static class ExternalPartyErrors
{
    public static Error NotFound(Guid id) => Error.NotFound(
        "ExternalParties.NotFound",
        $"لم يتم العثور على الجهة الخارجية بالمعرّف '{id}'.");

    public static readonly Error NameNotUnique = Error.Conflict(
        "ExternalParties.NameNotUnique",
        "يوجد طرف خارجي بالاسم العربي نفسه مسبقًا.");

    public static readonly Error CodeNotUnique = Error.Conflict(
        "ExternalParties.CodeNotUnique",
        "يوجد طرف خارجي بالرمز نفسه مسبقًا.");

    public static readonly Error Forbidden = Error.Forbidden(
        "ExternalParties.Forbidden",
        "لا تملك صلاحية إدارة الأطراف الخارجية.");

    public static Error RowVersionMismatch(Guid id, int expected, int? current) => Error.Conflict(
        "ExternalParties.RowVersionMismatch",
        "تم تعديل الجهة الخارجية بطلب آخر.",
        new { external_party_id = id, expected_row_version = expected, current_row_version = current });
}
