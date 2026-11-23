using Application.Abstractions.Messaging;

namespace Application.Employees.Depart;

/// <summary>
/// Atomically deactivates an employee and suspends the linked user account, preserving the
/// link and all history. The existing 0/1 status wire encoding is unchanged.
/// </summary>
public sealed record DepartEmployeeCommand(Guid EmployeeId) : ICommand;
