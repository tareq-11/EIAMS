namespace Application.Employees.GetList;

/// <summary>
/// The only server-owned sort field contracted for the employee directory. MVC's default enum
/// binding also accepts ordinals, so GetEmployeesQueryHandler validates the bound value against
/// this allowlist and rejects anything other than FullName (or an omitted value).
/// </summary>
public enum EmployeeSortField
{
    FullName
}
