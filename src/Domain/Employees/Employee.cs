using Domain.Common;
using SharedKernel;

namespace Domain.Employees;

public sealed class Employee : Entity, IAuditableEntity
{
    private Employee() { }

    public Guid OrgUnitId { get; private set; }
    public string FullName { get; private set; }
    public string EmployeeNumber { get; private set; }
    public string? JobTitle { get; private set; }

    /// <summary>Optional contact e-mail, canonicalised by <see cref="EmployeeContactRules"/>.</summary>
    public string? Email { get; private set; }

    /// <summary>Mandatory Syrian mobile number in canonical international form.</summary>
    public string Phone { get; private set; }

    public Status Status { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }

    public static Employee Create(
        Guid id,
        Guid orgUnitId,
        string fullName,
        string employeeNumber,
        string? jobTitle,
        string? email,
        string phone)
    {
        var employee = new Employee
        {
            Id = id,
            OrgUnitId = orgUnitId,
            FullName = fullName,
            EmployeeNumber = employeeNumber,
            JobTitle = jobTitle,
            Email = EmployeeContactRules.NormalizeEmail(email),
            Phone = EmployeeContactRules.NormalizePhone(phone) ?? phone?.Trim() ?? string.Empty,
            Status = Status.Active
        };

        employee.Raise(new EmployeeCreatedDomainEvent(employee.Id, employee.OrgUnitId));

        return employee;
    }

    public void UpdateDetails(string fullName, string? jobTitle, string? email, string phone)
    {
        FullName = fullName;
        JobTitle = jobTitle;
        Email = EmployeeContactRules.NormalizeEmail(email);
        Phone = EmployeeContactRules.NormalizePhone(phone) ?? phone?.Trim() ?? string.Empty;
        Raise(new EmployeeUpdatedDomainEvent(Id));
    }

    /// <summary>
    /// Reflects a change made on the linked user's profile onto this employee. Used by the reverse
    /// half of the two-way synchronisation; the handler performs both writes in one SaveChanges.
    /// </summary>
    public void SyncEmailFromUser(string email)
    {
        string normalized = EmployeeContactRules.NormalizeEmail(email) ?? string.Empty;
        if (Email == normalized)
        {
            return;
        }

        Email = normalized;
        Raise(new EmployeeUpdatedDomainEvent(Id));
    }

    public void SetStatus(Status status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;

        Raise(new EmployeeStatusChangedDomainEvent(Id, status));
    }
}
