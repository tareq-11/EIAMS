using Application.Abstractions.Messaging;

namespace Application.Users.UnlinkEmployee;

/// <summary>
/// Permanently severs a User → Employee link. Legal only for an Inactive employee and a
/// Suspended account, and only for an administrator with employees.manage at the employee's Site.
/// </summary>
public sealed record UnlinkUserFromEmployeeCommand(Guid UserId, Guid EmployeeId) : ICommand;
