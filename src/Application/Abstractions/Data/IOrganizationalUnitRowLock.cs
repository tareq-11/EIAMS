namespace Application.Abstractions.Data;

/// <summary>
/// Acquires transaction-scoped row locks on organizational-unit rows so a subtree-wide status
/// change cannot race with a concurrent child creation or sibling status change. The caller must
/// invoke this from inside an active <see cref="IApplicationTransaction"/>; ids should be supplied
/// in a stable (ascending) order so all callers acquire rows in the same order and cannot deadlock.
/// </summary>
public interface IOrganizationalUnitRowLock
{
    Task AcquireAsync(IReadOnlyCollection<Guid> organizationalUnitIds, CancellationToken cancellationToken);
}
