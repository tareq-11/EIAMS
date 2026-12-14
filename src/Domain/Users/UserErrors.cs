using SharedKernel;

namespace Domain.Users;

public static class UserErrors
{
    public static Error NotFound(Guid userId) => Error.NotFound(
        "Users.NotFound",
        $"لم يتم العثور على المستخدم بالمعرّف '{userId}'");

    public static readonly Error NotFoundByUsername = Error.NotFound(
        "Users.NotFound",
        "لم يتم العثور على المستخدم باسم المستخدم المحدد");

    public static readonly Error UsernameTooLong = Error.Problem(
        "Users.UsernameTooLong",
        "اسم المستخدم طويل جداً بعد التطبيع.");

    public static readonly Error LoginProtectionUnavailable = Error.Unavailable(
        "Users.LoginUnavailable",
        "المصادقة غير متاحة مؤقتًا.");

    public static Error Unauthorized() => Error.Forbidden(
        "Users.Unauthorized",
        "لا تملك صلاحية تنفيذ هذا الإجراء.");

    public static readonly Error EmailNotUnique = Error.Conflict(
        "Users.EmailNotUnique",
        "البريد الإلكتروني المقدم غير فريد");

    /// <summary>
    /// A stale <c>expectedRowVersion</c>. Reported as a conflict so the client reloads
    /// the authoritative account and re-applies the change deliberately, rather than
    /// overwriting a concurrent edit or a suspension.
    /// </summary>
    public static Error RowVersionMismatch(Guid userId, int expectedRowVersion, int currentRowVersion) =>
        Error.Conflict(
            "Users.RowVersionMismatch",
            "تم تعديل حساب المستخدم بواسطة طلب آخر",
            new
            {
                user_id = userId,
                expected_row_version = expectedRowVersion,
                current_row_version = currentRowVersion
            });

    public static readonly Error UsernameNotUnique = Error.Conflict(
        "Users.UsernameNotUnique",
        "اسم المستخدم المقدم مستخدم بالفعل.");

    public static readonly Error AdministratorRecoveryUnavailable = Error.Forbidden(
        "Users.AdministratorRecoveryUnavailable",
        "استرداد المسؤول غير متاح.");

    public static readonly Error EmployeeAlreadyLinked = Error.Conflict(
        "Users.EmployeeAlreadyLinked",
        "الموظف مرتبط مسبقاً بحساب مستخدم آخر.");

    /// <summary>
    /// LDR-04: an account may be linked at most once, even to the same employee again.
    /// </summary>
    public static readonly Error AlreadyLinkedToEmployee = Error.Conflict(
        "Users.AlreadyLinkedToEmployee",
        "المستخدم مرتبط مسبقًا بموظف؛ إعادة الربط غير مسموح بها.");

    public static readonly Error NotLinkedToEmployee = Error.Conflict(
        "Users.NotLinkedToEmployee",
        "المستخدم غير مرتبط بالموظف المحدد.");

    /// <summary>
    /// Unlink is only legal after the employee has been deactivated AND the account suspended.
    /// </summary>
    public static readonly Error UnlinkPreconditionsNotMet = Error.Conflict(
        "Users.UnlinkPreconditionsNotMet",
        "يتطلب فك الارتباط موظفًا غير نشط وحساب مستخدم موقوفًا.");

    /// <summary>
    /// Permanent ban: once unlinked, that employee record can never be linked again.
    /// </summary>
    public static readonly Error EmployeeRelinkForbidden = Error.Conflict(
        "Users.EmployeeRelinkForbidden",
        "تم فك ارتباط هذا الموظف مسبقًا ولا يمكن ربطه بأي مستخدم مجددًا.");

    public static readonly Error Suspended = Error.Forbidden(
        "Users.Suspended",
        "حساب المستخدم موقوف.");

    public static readonly Error AdministrationRequiresEnterpriseScope = Error.Forbidden(
        "Users.AdministrationRequiresEnterpriseScope",
        "تتطلب إدارة المستخدمين نطاق المؤسسة.");

    public static readonly Error SelfSuspensionNotAllowed = Error.Conflict(
        "Users.SelfSuspensionNotAllowed",
        "لا يمكنك إيقاف حسابك الخاص.");

    public static readonly Error InvalidRefreshToken = Error.Problem(
        "Users.InvalidRefreshToken",
        "رمز التحديث المقدم غير صالح أو انتهت صلاحيته");
}
