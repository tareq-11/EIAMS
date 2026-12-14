using SharedKernel;

namespace Domain.Roles;

public static class RoleErrors
{
    public static Error AllowedScopeTypesConflictWithAssignments(Guid roleId) => Error.Conflict(
        "Roles.AllowedScopeTypesConflictWithAssignments",
        $"أنواع النطاق المسموحة للدور '{roleId}' من شأنها إبطال إسناد مستخدم قائم.");
    public static Error NotFound(Guid roleId) => Error.NotFound(
        "Roles.NotFound",
        $"لم يتم العثور على الدور بالمعرّف '{roleId}'");

    public static Error RowVersionMismatch(Guid roleId, int expected, int? current) => Error.Conflict(
        "Roles.RowVersionMismatch",
        "تم تعديل الدور بواسطة طلب آخر.",
        new { role_id = roleId, expected_row_version = expected, current_row_version = current });

    /// <summary>
    /// One or more submitted codes are not part of the active permission vocabulary. Reported
    /// without applying anything, because a wholesale replacement is all-or-nothing.
    /// </summary>
    public static Error UnknownPermissionCodes(IReadOnlyCollection<string> codes) => Error.Problem(
        "Roles.UnknownPermissionCodes",
        "واحد أو أكثر من رموز الصلاحيات ليست جزءاً من كتالوج الصلاحيات النشط.",
        new { permission_codes = codes });

    /// <summary>
    /// A submitted code is catalogued but can never take effect for this role, because none of its
    /// allowed scope types overlap the role's. Accepting it would record a grant that grants
    /// nothing at any scope the role can occupy, which is indistinguishable from a working grant in
    /// the audit trail and in every permission surface.
    /// </summary>
    public static Error PermissionCodesNotAllowedForRoleScopes(
        IReadOnlyCollection<IncompatiblePermissionCode> incompatible) => Error.Problem(
        "Roles.PermissionCodesNotAllowedForRoleScopes",
        "لا يمكن منح صلاحية أو أكثر لهذا الدور لأن أنواع نطاقاتها المسموحة لا تتداخل مع نطاقات الدور.",
        new { incompatible });

    public static readonly Error NameNotUnique = Error.Conflict(
        "Roles.NameNotUnique",
        "اسم الدور المقدم غير فريد");

    public static readonly Error Forbidden = Error.Forbidden(
        "Roles.Forbidden",
        "لا تملك صلاحية إدارة الأدوار.");

    public static readonly Error OrganizationalUnitAssignmentNotAllowed = Error.Problem(
        "Roles.OrganizationalUnitAssignmentNotAllowed",
        "الوحدة التنظيمية مورد أعمال ولا يمكن إعلانه كنطاق إسناد للدور.");

    public static readonly Error BuiltInRoleImmutable = Error.Conflict(
        "Roles.BuiltInRoleImmutable",
        "لا يمكن تعديل دور المسؤول المدمج في النظام.");

    /// <summary>
    /// A seeded reference role was asked to change the scope types it may be assigned at.
    /// <para>
    /// Reported as a conflict rather than a validation error because the request is well-formed and
    /// would be accepted for any other role; what is refused is the privilege it would grant, not its
    /// shape. <paramref name="roleId"/> and the submitted set are returned so a client can show what
    /// was attempted instead of only that something was.
    /// </para>
    /// </summary>
    public static Error SeededRoleScopeTypesImmutable(
        Guid roleId,
        IReadOnlyCollection<string> requestedScopeTypes) => Error.Conflict(
        "Roles.SeededRoleScopeTypesImmutable",
        "أنواع نطاق دور مرجعي مُعدّ مسبقاً ثابتة عند الإنشاء ولا يمكن تغييرها.",
        new { role_id = roleId, requested_scope_types = requestedScopeTypes });

    /// <summary>
    /// A permission code paired with the scope types it is valid at, so a rejected request can say
    /// which code conflicted and why instead of only that something did.
    /// </summary>
    public sealed record IncompatiblePermissionCode(string Code, IReadOnlyCollection<string> AllowedScopeTypes);
}
