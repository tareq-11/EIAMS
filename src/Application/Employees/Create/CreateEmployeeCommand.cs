using Application.Abstractions.Messaging;

namespace Application.Employees.Create;

public sealed record CreateEmployeeCommand(
    Guid OrgUnitId,
    string FullName,
    string EmployeeNumber,
    string? JobTitle,
    string? Email,
    string Phone) : ICommand<Guid>;
