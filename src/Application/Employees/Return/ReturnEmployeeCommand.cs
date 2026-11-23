using Application.Abstractions.Messaging;

namespace Application.Employees.Return;

/// <summary>
/// Reactivates a departed employee and the linked user account in one atomic operation,
/// reusing the same employee record and the same link. Status encoding stays 0/1.
/// </summary>
public sealed record ReturnEmployeeCommand(Guid EmployeeId) : ICommand;
