using SharedKernel;

namespace Domain.Users;

/// <summary>
/// Raised when an administrator permanently severs the link between a user account and an
/// employee record. The employee id is carried so the permanent re-link ban can be traced.
/// </summary>
public sealed record UserUnlinkedFromEmployeeDomainEvent(Guid UserId, Guid EmployeeId) : IDomainEvent;
