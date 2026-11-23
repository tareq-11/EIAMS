using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.AuditLogs;
using Domain.Common;
using Domain.OrganizationalUnits;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.OrganizationalUnits.SetStatus;

internal sealed class SetOrganizationalUnitStatusCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IOrganizationalUnitRowLock rowLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IAuditOperationContextAccessor auditContext)
    : ICommandHandler<SetOrganizationalUnitStatusCommand>
{
    // A full subtree can contain thousands of ids. Emitting every Guid as a JSON array would blow
    // past AuditLog.MaxSummaryBytes (16384) at roughly 420 units and roll back an otherwise valid
    // status change. Keep the field, but store a bounded, still-useful representation instead.
    private const int AffectedUnitIdSampleLimit = 16;

    public Task<Result> Handle(SetOrganizationalUnitStatusCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                // Resolve the owning site without tracking anything before taking the site-wide
                // advisory lock. The lock key is shared with Create so child creation and subtree
                // status changes are mutually exclusive for a site.
                Guid? initialSiteId = await context.OrganizationalUnits
                    .AsNoTracking()
                    .Where(unit => unit.Id == command.OrganizationalUnitId)
                    .Select(unit => (Guid?)unit.SiteId)
                    .SingleOrDefaultAsync(ct);

                if (initialSiteId is null)
                {
                    return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
                }

                await applicationLock.AcquireAsync($"organizational-unit-tree:{initialSiteId.Value}", ct);

                // Re-read the target after acquiring the lock: it may have been changed by a
                // competing operation that committed just before we were granted the lock.
                OrganizationalUnit? unit = await context.OrganizationalUnits
                    .SingleOrDefaultAsync(item => item.Id == command.OrganizationalUnitId, ct);

                if (unit is null)
                {
                    return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
                }

                Guid siteId = unit.SiteId;

                // Out-of-scope units are hidden as 404; in-scope units require the manage permission.
                if (!await scopeAuthorizationService.CanAccessOrganizationalUnitAsync(userContext.UserId, unit.Id, ct))
                {
                    return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
                }

                bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
                    userContext.UserId,
                    PermissionCodes.OrganizationalUnits.Manage,
                    ScopeType.Site,
                    siteId,
                    ct);

                if (!authorized)
                {
                    return Result.Failure(OrganizationalUnitErrors.Forbidden);
                }

                // Discover the subtree (target + all descendants) by walking ParentId links.
                List<OrganizationalUnit> siteUnits = await context.OrganizationalUnits
                    .AsNoTracking()
                    .Where(item => item.SiteId == siteId)
                    .ToListAsync(ct);

                var childrenByParent = siteUnits
                    .Where(item => item.ParentId.HasValue)
                    .GroupBy(item => item.ParentId!.Value)
                    .ToDictionary(group => group.Key, group => group.ToList());

                HashSet<Guid> subtreeIds = [];
                Stack<Guid> pending = new();
                pending.Push(unit.Id);

                while (pending.Count > 0)
                {
                    Guid current = pending.Pop();

                    if (!subtreeIds.Add(current))
                    {
                        continue;
                    }

                    if (childrenByParent.TryGetValue(current, out List<OrganizationalUnit>? children))
                    {
                        foreach (OrganizationalUnit child in children)
                        {
                            pending.Push(child.Id);
                        }
                    }
                }

                Guid[] orderedIds = subtreeIds.OrderBy(id => id).ToArray();

                // Row locks in ascending order so overlapping trees cannot deadlock. The site lock
                // above already prevents structural changes, but row locks also serialize status
                // writes coming from any path that does not take the site advisory lock.
                await rowLock.AcquireAsync(orderedIds, ct);

                // Re-read the subtree through tracking after locking, and verify it is stable.
                List<OrganizationalUnit> subtree = await context.OrganizationalUnits
                    .Where(item => orderedIds.Contains(item.Id))
                    .ToListAsync(ct);

                if (subtree.Count != subtreeIds.Count)
                {
                    return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
                }

                string auditAction;

                if (command.Status == Status.Inactive)
                {
                    Guid? blockingUnitId = await context.Employees
                        .AsNoTracking()
                        .Where(employee => orderedIds.Contains(employee.OrgUnitId))
                        .Select(employee => (Guid?)employee.OrgUnitId)
                        .FirstOrDefaultAsync(ct);

                    if (blockingUnitId.HasValue)
                    {
                        return Result.Failure(OrganizationalUnitErrors.EmployeeBlocksDeactivate(blockingUnitId.Value));
                    }

                    foreach (OrganizationalUnit descendant in subtree)
                    {
                        descendant.SetStatus(Status.Inactive);
                    }

                    auditAction = AuditActions.Deactivate;
                }
                else
                {
                    // Every ancestor up to the root must already be Active.
                    var unitsById = siteUnits.ToDictionary(item => item.Id);
                    Guid? ancestorId = unit.ParentId;

                    while (ancestorId is Guid currentAncestorId)
                    {
                        if (!unitsById.TryGetValue(currentAncestorId, out OrganizationalUnit? ancestor) ||
                            ancestor.Status != Status.Active)
                        {
                            return Result.Failure(
                                OrganizationalUnitErrors.ParentNotActiveForReactivate(command.OrganizationalUnitId));
                        }

                        ancestorId = ancestor.ParentId;
                    }

                    // Duplicate codes inside the activation set would both become Active.
                    string? duplicateCode = subtree
                        .GroupBy(item => item.Code)
                        .Where(group => group.Count() > 1)
                        .Select(group => (string?)group.Key)
                        .FirstOrDefault();

                    if (duplicateCode is not null)
                    {
                        return Result.Failure(OrganizationalUnitErrors.CodeConflictOnReactivate(duplicateCode));
                    }

                    // A code may also be reused by an Active unit outside the activation set.
                    string[] activationCodes = subtree.Select(item => item.Code).Distinct().ToArray();
                    string? externalConflict = await context.OrganizationalUnits
                        .AsNoTracking()
                        .Where(item => item.SiteId == siteId
                            && item.Status == Status.Active
                            && !orderedIds.Contains(item.Id)
                            && activationCodes.Contains(item.Code))
                        .Select(item => (string?)item.Code)
                        .FirstOrDefaultAsync(ct);

                    if (externalConflict is not null)
                    {
                        return Result.Failure(OrganizationalUnitErrors.CodeConflictOnReactivate(externalConflict));
                    }

                    foreach (OrganizationalUnit descendant in subtree)
                    {
                        descendant.SetStatus(Status.Active);
                    }

                    auditAction = AuditActions.Reactivate;
                }

                // Per-entity diff capture is suppressed for the whole tree: a single synthetic
                // header below is the one audit record for this operation. Suppression is scoped
                // to this operation's descriptor - other commands still audit the type normally.
                auditContext.Current?.SuppressEntityType("OrganizationalUnit");

                // Save the state changes first, with no synthetic subject queued yet: this save
                // writes state only. The audit header is emitted by the second save below, inside
                // the same transaction, so an audit failure rolls the state changes back.
                await context.SaveChangesAsync(ct);

                // Hash the complete ordered set without materialising one large intermediate string,
                // so even a very large subtree stays auditable and the summary stays bounded.
                using var affectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (Guid affectedId in orderedIds)
                {
                    affectedHash.AppendData(Encoding.UTF8.GetBytes(affectedId.ToString("D")));
                }

                auditContext.RecordSynthetic(new AuditSyntheticSubject(
                    unit.Id,
                    "OrganizationalUnit",
                    userContext.UserId,
                    auditAction,
                    nameof(SetOrganizationalUnitStatusCommand),
                    JsonSerializer.Serialize(new
                    {
                        targetUnitId = unit.Id,
                        siteId,
                        affectedUnitIds = new
                        {
                            count = orderedIds.Length,
                            sample = orderedIds.Take(AffectedUnitIdSampleLimit).ToArray(),
                            sha256 = Convert.ToHexString(affectedHash.GetHashAndReset())
                        }
                    })));

                await context.SaveChangesAsync(ct);

                return Result.Success();
            },
            cancellationToken);
}
