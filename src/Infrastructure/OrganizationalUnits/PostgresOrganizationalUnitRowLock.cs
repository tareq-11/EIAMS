using Application.Abstractions.Data;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.OrganizationalUnits;

/// <summary>
/// Locks organizational-unit rows with a single deterministic <c>SELECT ... ORDER BY id FOR UPDATE</c>
/// statement. Callers pass ids pre-sorted ascending so concurrent subtree operations acquire rows in
/// the same order and cannot deadlock. Must run inside an active <see cref="IApplicationTransaction"/>.
/// </summary>
internal sealed class PostgresOrganizationalUnitRowLock(ApplicationDbContext dbContext)
    : IOrganizationalUnitRowLock
{
    public async Task AcquireAsync(
        IReadOnlyCollection<Guid> organizationalUnitIds,
        CancellationToken cancellationToken)
    {
        Guid[] idsArray = organizationalUnitIds.Distinct().OrderBy(id => id).ToArray();

        if (idsArray.Length == 0)
        {
            return;
        }

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Organizational unit row locks require an active database transaction.");
        }

        // Npgsql parameterizes the Guid[] captured by the interpolated handler as a single uuid[]
        // parameter; ordering the statement makes lock acquisition deterministic across callers.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM organizational_units WHERE id = ANY({idsArray}) ORDER BY id ASC FOR UPDATE",
            cancellationToken);
    }
}
