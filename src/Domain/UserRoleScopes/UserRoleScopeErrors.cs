using Domain.Common;
using SharedKernel;

namespace Domain.UserRoleScopes;

public static class UserRoleScopeErrors
{
    public static Error NotFound(Guid userRoleScopeId) => Error.NotFound(
        "UserRoleScopes.NotFound",
        $"لم يتم العثور على نطاق دور المستخدم بالمعرّف '{userRoleScopeId}'");

    public static readonly Error AlreadyGranted = Error.Conflict(
        "UserRoleScopes.AlreadyGranted",
        "لدى المستخدم هذا الدور ممنوحًا مسبقًا في هذا النطاق");

    public static Error AssignmentNotFound(Guid userId) => Error.NotFound(
        "UserRoleScopes.AssignmentNotFound",
        $"لا يملك المستخدم بالمعرّف '{userId}' تعيين دور ونطاق");

    public static Error NoAssignment(Guid userId) => Error.NotFound(
        "UserRoleScopes.NoAssignment",
        $"لا يملك المستخدم بالمعرّف '{userId}' دورًا أو نطاقًا نشطًا مُعيّنًا");

    public static Error MultipleAssignments(Guid userId) => Error.Conflict(
        "UserRoleScopes.MultipleAssignments",
        "لدى المستخدم تعيينات متعددة نشطة للدور والنطاق");

    public static readonly Error UserAlreadyAssigned = Error.Conflict(
        "UserRoleScopes.UserAlreadyAssigned",
        "لدى المستخدم تعيين دور ونطاق مسبقًا. استبدل التعيين بدلًا من منح تعيين آخر");

    public static readonly Error ScopeIdRequired = Error.Problem(
        "UserRoleScopes.ScopeIdRequired",
        "مطلوب معرّف النطاق لتعيينات الموقع والمستودع");

    public static readonly Error OrganizationalUnitAssignmentNotAllowed = Error.Problem(
        "UserRoleScopes.OrganizationalUnitAssignmentNotAllowed",
        "الوحدة التنظيمية مورد أعمال ولا يمكن إسنادها كنطاق مستخدم");

    public static readonly Error ScopeIdMustBeNull = Error.Problem(
        "UserRoleScopes.ScopeIdMustBeNull",
        "يجب عدم توفير معرّف النطاق لمنح نطاق المؤسسة");

    public static Error ScopeTargetNotFound(Guid scopeId) => Error.NotFound(
        "UserRoleScopes.ScopeTargetNotFound",
        $"لم يتم العثور على هدف النطاق بالمعرّف '{scopeId}'");

    public static Error ScopeTargetInactive(Guid scopeId) => Error.Conflict(
        "UserRoleScopes.ScopeTargetInactive",
        $"هدف النطاق بالمعرّف '{scopeId}' غير مفعّل");

    public static Error RoleNotAllowedAtScope(Guid roleId, ScopeType scopeType) => Error.Conflict(
        "UserRoleScopes.RoleNotAllowedAtScope",
        $"لا يمكن تعيين الدور بالمعرّف '{roleId}' في نطاق '{scopeType}'");

    public static readonly Error AssignmentOutsideAdministratorScope = Error.Forbidden(
        "UserRoleScopes.AssignmentOutsideAdministratorScope",
        "التعيين المطلوب خارج نطاق التخويل الخاص بك");

    public static readonly Error CannotRemoveLastEnterpriseAdministrator = Error.Conflict(
        "UserRoleScopes.CannotRemoveLastEnterpriseAdministrator",
        "لا يمكن إزالة آخر تعيين لمشرف المؤسسة الرئيسي");

    public static Error RowVersionMismatch(Guid userId, int expectedRowVersion, int currentRowVersion) => Error.Conflict(
        "UserRoleScopes.RowVersionMismatch",
        "تم تعديل تعيين الدور والنطاق بواسطة طلب آخر",
        new { user_id = userId, expected_row_version = expectedRowVersion, current_row_version = currentRowVersion });

    public static readonly Error ResourceOutsideScope = Error.Forbidden(
        "UserRoleScopes.ResourceOutsideScope",
        "المورد المطلوب خارج نطاق التخويل الخاص بك");

    public static readonly Error Forbidden = Error.Forbidden(
        "UserRoleScopes.Forbidden",
        "لا تملك صلاحية إدارة منح الأدوار.");
}
