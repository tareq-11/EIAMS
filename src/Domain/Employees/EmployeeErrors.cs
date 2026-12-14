using SharedKernel;

namespace Domain.Employees;

public static class EmployeeErrors
{
    public static Error NotFound(Guid employeeId) => Error.NotFound(
        "Employees.NotFound",
        $"لم يتم العثور على الموظف بالمعرّف '{employeeId}'.");

    public static readonly Error EmployeeNumberNotUnique = Error.Conflict(
        "Employees.EmployeeNumberNotUnique",
        "رقم الموظف المقدم غير فريد");

    public static readonly Error EmailNotUnique = Error.Conflict(
        "Employees.EmailNotUnique",
        "البريد الإلكتروني المقدم غير فريد");

    public static readonly Error CannotDepartInactiveEmployee = Error.Conflict(
        "Employees.CannotDepartInactiveEmployee",
        "يمكن وضع علامة مغادر على الموظف النشط فقط.");

    public static readonly Error CannotReturnActiveEmployee = Error.Conflict(
        "Employees.CannotReturnActiveEmployee",
        "يمكن إعادة الموظف المغادر فقط.");

    public static Error OrganizationalUnitNotFound(Guid organizationalUnitId) => Error.NotFound(
        "Employees.OrganizationalUnitNotFound",
        $"لم يتم العثور على الوحدة التنظيمية بالمعرّف '{organizationalUnitId}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "Employees.Forbidden",
        "لا تملك صلاحية إدارة الموظفين في هذا الموقع.");
}
