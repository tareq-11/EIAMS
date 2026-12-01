using System.Collections.Concurrent;
using Application.Abstractions.Authorization;
using Domain.Common;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace Infrastructure.Authorization;

internal sealed class ScopeAuthorizationService(
    ApplicationDbContext context,
    HybridCache hybridCache,
    AuthorizationVersionProvider authorizationVersionProvider,
    AuthorizationCacheCoalescingTracker coalescingTracker) : IScopeAuthorizationService, IEffectivePermissionService
{
    // A corrupt/imported parent graph must not make authorization traversal unbounded.
    // Depth is inclusive of the scoped root (root = 0), so a scope can cover 65 levels.
    private const int MaximumOrganizationalUnitHierarchyDepth = 64;
    // Freeze the first coherent authorization snapshot for this user in the current DI scope.
    // Revocation takes effect for subsequent requests; an already-running request is not
    // partially re-authorized against a different assignment midway through its handler.
    private readonly ConcurrentDictionary<Guid, Lazy<Task<UserAuthorizationSnapshot>>> requestSnapshots = new();

    public async Task<UserAuthorizationAssignment?> GetUserAssignmentAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Assignment;
    }

    public async Task<bool> HasPermissionAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserPermissionScopeGrant> grants = (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants;
        return grants.Any(grant => grant.PermissionCode == permission) ||
               permission == PermissionCodes.Catalog.View &&
               grants.Any(grant => grant.PermissionCode == PermissionCodes.Catalog.Manage);
    }

    public async Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        string[] permissions = (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants
            .Select(grant => grant.PermissionCode)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (permissions.Contains(PermissionCodes.Catalog.Manage, StringComparer.Ordinal))
        {
            permissions = permissions.Append(PermissionCodes.Catalog.View).Distinct(StringComparer.Ordinal).ToArray();
        }

        return permissions.Order(StringComparer.Ordinal).ToArray();
    }

    public async Task<bool> HasPermissionInScopeAsync(
        Guid userId,
        string permission,
        ScopeType scopeType,
        Guid? scopeId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserPermissionScopeGrant> grants =
            (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants;
        UserPermissionScopeGrant? grant = grants.FirstOrDefault(item => item.PermissionCode == permission) ??
            (permission == PermissionCodes.Catalog.View
                ? grants.FirstOrDefault(item => item.PermissionCode == PermissionCodes.Catalog.Manage)
                : null);

        return grant is not null && await AssignmentContainsAsync(
            grant.ScopeType,
            grant.ScopeId,
            scopeType,
            scopeId,
            cancellationToken);
    }

    public async Task<CatalogReadScope?> GetCatalogReadScopeAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserPermissionScopeGrant> grants =
            (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants;
        UserPermissionScopeGrant? grant = grants
            .FirstOrDefault(item => item.PermissionCode == PermissionCodes.Catalog.View) ??
            grants.FirstOrDefault(item => item.PermissionCode == PermissionCodes.Catalog.Manage);

        return grant is null ? null : new CatalogReadScope(grant.ScopeType, grant.ScopeId);
    }

    public async Task<bool> CanAccessSiteAsync(
        Guid userId,
        Guid siteId,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await GetUserAssignmentAsync(userId, cancellationToken);

        if (assignment is null)
        {
            return false;
        }

        return assignment.ScopeType switch
        {
            ScopeType.Enterprise => true,
            ScopeType.Site => assignment.ScopeId == siteId,
            ScopeType.Warehouse => await context.Warehouses
                .AsNoTracking()
                .AnyAsync(warehouse => warehouse.Id == assignment.ScopeId && warehouse.SiteId == siteId, cancellationToken),
            _ => false
        };
    }

    public async Task<bool> CanAccessOrganizationalUnitAsync(
        Guid userId,
        Guid organizationalUnitId,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await GetUserAssignmentAsync(userId, cancellationToken);

        return assignment is not null && await AssignmentContainsAsync(
            assignment.ScopeType,
            assignment.ScopeId,
            ScopeType.OrganizationalUnit,
            organizationalUnitId,
            cancellationToken);
    }

    public async Task<bool> CanAccessWarehouseAsync(
        Guid userId,
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await GetUserAssignmentAsync(userId, cancellationToken);

        return assignment is not null && await AssignmentContainsAsync(
            assignment.ScopeType,
            assignment.ScopeId,
            ScopeType.Warehouse,
            warehouseId,
            cancellationToken);
    }

    public async Task<bool> CanAccessPartyAsync(
        Guid userId,
        PartyType partyType,
        Guid partyId,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await GetUserAssignmentAsync(userId, cancellationToken);

        if (assignment is null)
        {
            return false;
        }

        if (assignment.ScopeType == ScopeType.Enterprise)
        {
            return true;
        }

        if (partyType == PartyType.External)
        {
            return true;
        }

        if (partyType == PartyType.Site)
        {
            return await CanAccessSiteAsync(userId, partyId, cancellationToken);
        }

        Guid? organizationalUnitId = partyType switch
        {
            PartyType.OrganizationalUnit => partyId,
            PartyType.Employee => await context.Employees
                .AsNoTracking()
                .Where(employee => employee.Id == partyId)
                .Select(employee => (Guid?)employee.OrgUnitId)
                .SingleOrDefaultAsync(cancellationToken),
            _ => null
        };

        if (!organizationalUnitId.HasValue)
        {
            return false;
        }

        if (assignment.ScopeType == ScopeType.Warehouse && assignment.ScopeId.HasValue)
        {
            Guid? owningOrganizationalUnitId = await context.Warehouses
                .AsNoTracking()
                .Where(warehouse => warehouse.Id == assignment.ScopeId.Value)
                .Select(warehouse => warehouse.OrganizationalUnitId)
                .SingleOrDefaultAsync(cancellationToken);

            return owningOrganizationalUnitId.HasValue &&
                   await IsOrganizationalUnitDescendantAsync(
                       owningOrganizationalUnitId.Value,
                       organizationalUnitId.Value,
                       cancellationToken);
        }

        return await AssignmentContainsAsync(
            assignment.ScopeType,
            assignment.ScopeId,
            ScopeType.OrganizationalUnit,
            organizationalUnitId,
            cancellationToken);
    }

    public async Task<PartyAccessScope> GetPartyAccessScopeAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await GetUserAssignmentAsync(userId, cancellationToken);

        if (assignment is null)
        {
            return new PartyAccessScope(false, false, new HashSet<Guid>(), new HashSet<Guid>());
        }

        if (assignment.ScopeType == ScopeType.Enterprise)
        {
            return new PartyAccessScope(true, true, new HashSet<Guid>(), new HashSet<Guid>());
        }

        if (!assignment.ScopeId.HasValue)
        {
            return new PartyAccessScope(true, false, new HashSet<Guid>(), new HashSet<Guid>());
        }

        Guid? siteId;
        Guid[] organizationalUnitIds;

        if (assignment.ScopeType == ScopeType.Site)
        {
            siteId = assignment.ScopeId.Value;
            organizationalUnitIds = await context.OrganizationalUnits
                .AsNoTracking()
                .Where(unit => unit.SiteId == siteId.Value)
                .Select(unit => unit.Id)
                .ToArrayAsync(cancellationToken);
        }
        else
        {
            var warehouse = await context.Warehouses
                .AsNoTracking()
                .Where(item => item.Id == assignment.ScopeId.Value)
                .Select(item => new { item.SiteId, item.OrganizationalUnitId })
                .SingleOrDefaultAsync(cancellationToken);

            siteId = warehouse?.SiteId;
            organizationalUnitIds = warehouse?.OrganizationalUnitId is Guid organizationalUnitId
                ? await GetDescendantOrganizationalUnitIdsAsync(organizationalUnitId, cancellationToken)
                : [];
        }

        return new PartyAccessScope(
            true,
            false,
            siteId.HasValue ? new HashSet<Guid> { siteId.Value } : new HashSet<Guid>(),
            organizationalUnitIds.ToHashSet());
    }

    public async Task<SitePermissionScope> GetSitePermissionScopeAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken)
    {
        UserPermissionScopeGrant? grant = (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants
            .FirstOrDefault(item => item.PermissionCode == permission);

        if (grant is null)
        {
            return new SitePermissionScope(false, new HashSet<Guid>());
        }

        if (grant.ScopeType == ScopeType.Enterprise)
        {
            return new SitePermissionScope(true, new HashSet<Guid>());
        }

        Guid? siteId = grant.ScopeType switch
        {
            ScopeType.Site => grant.ScopeId,
            ScopeType.Warehouse => await context.Warehouses
                .AsNoTracking()
                .Where(warehouse => warehouse.Id == grant.ScopeId)
                .Select(warehouse => (Guid?)warehouse.SiteId)
                .SingleOrDefaultAsync(cancellationToken),
            _ => null
        };

        return new SitePermissionScope(
            false,
            siteId.HasValue ? new HashSet<Guid> { siteId.Value } : new HashSet<Guid>());
    }

    public async Task<OrganizationalUnitPermissionScope> GetOrganizationalUnitPermissionScopeAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken)
    {
        UserPermissionScopeGrant? grant = (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants
            .FirstOrDefault(item => item.PermissionCode == permission);

        if (grant is null)
        {
            return new OrganizationalUnitPermissionScope(false, new HashSet<Guid>());
        }

        if (grant.ScopeType == ScopeType.Enterprise)
        {
            return new OrganizationalUnitPermissionScope(true, new HashSet<Guid>());
        }

        // A warehouse-scoped grant is bound to the warehouse's Site, so it expands to the
        // organizational units of that Site (never an empty set, never another Site's units).
        Guid? siteId = grant.ScopeType switch
        {
            ScopeType.Site => grant.ScopeId,
            ScopeType.Warehouse when grant.ScopeId.HasValue => await context.Warehouses
                .AsNoTracking()
                .Where(warehouse => warehouse.Id == grant.ScopeId.Value)
                .Select(warehouse => (Guid?)warehouse.SiteId)
                .SingleOrDefaultAsync(cancellationToken),
            _ => null
        };

        Guid[] unitIds = siteId.HasValue
            ? await context.OrganizationalUnits
                .AsNoTracking()
                .Where(unit => unit.SiteId == siteId.Value)
                .Select(unit => unit.Id)
                .ToArrayAsync(cancellationToken)
            : [];

        return new OrganizationalUnitPermissionScope(false, unitIds.ToHashSet());
    }

    public async Task<WarehousePermissionScope> GetWarehousePermissionScopeAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken)
    {
        UserPermissionScopeGrant? grant = (await GetAuthorizationSnapshotAsync(userId, cancellationToken)).Grants
            .FirstOrDefault(item => item.PermissionCode == permission);

        if (grant is null)
        {
            return new WarehousePermissionScope(false, new HashSet<Guid>());
        }

        if (grant.ScopeType == ScopeType.Enterprise)
        {
            return new WarehousePermissionScope(true, new HashSet<Guid>());
        }

        Guid[] warehouseIds = grant.ScopeType switch
        {
            ScopeType.Site when grant.ScopeId.HasValue => await context.Warehouses
                .AsNoTracking()
                .Where(warehouse => warehouse.SiteId == grant.ScopeId.Value)
                .Select(warehouse => warehouse.Id)
                .ToArrayAsync(cancellationToken),
            ScopeType.Warehouse when grant.ScopeId.HasValue => [grant.ScopeId.Value],
            _ => []
        };

        return new WarehousePermissionScope(false, warehouseIds.ToHashSet());
    }

    private async Task<bool> AssignmentContainsAsync(
        ScopeType assignmentType,
        Guid? assignmentScopeId,
        ScopeType resourceType,
        Guid? resourceId,
        CancellationToken cancellationToken)
    {
        if (assignmentType == ScopeType.Enterprise)
        {
            return true;
        }

        if (resourceType == ScopeType.Enterprise || resourceId is null || assignmentScopeId is null)
        {
            return false;
        }

        if (assignmentType == resourceType)
        {
            return assignmentScopeId == resourceId;
        }

        if (assignmentType == ScopeType.Site && resourceType == ScopeType.OrganizationalUnit)
        {
            return await context.OrganizationalUnits
                .AsNoTracking()
                .AnyAsync(
                    unit => unit.Id == resourceId.Value && unit.SiteId == assignmentScopeId.Value,
                    cancellationToken);
        }

        if (resourceType != ScopeType.Warehouse)
        {
            return false;
        }

        var warehouse = await context.Warehouses
            .AsNoTracking()
            .Where(item => item.Id == resourceId.Value)
            .Select(item => new { item.SiteId, item.OrganizationalUnitId })
            .SingleOrDefaultAsync(cancellationToken);

        if (warehouse is null)
        {
            return false;
        }

        if (assignmentType == ScopeType.Site)
        {
            return warehouse.SiteId == assignmentScopeId.Value;
        }

        return false;
    }

    private async Task<bool> IsOrganizationalUnitDescendantAsync(
        Guid ancestorId,
        Guid candidateId,
        CancellationToken cancellationToken)
    {
        Guid[] descendantIds = await GetDescendantOrganizationalUnitIdsAsync(ancestorId, cancellationToken);
        return descendantIds.Contains(candidateId);
    }

    private async Task<Guid[]> GetDescendantOrganizationalUnitIdsAsync(
        Guid organizationalUnitId,
        CancellationToken cancellationToken) =>
        await GetOrCreateAsync(
            $"org-units:descendants:{organizationalUnitId}",
            "organizational_unit_descendants",
            async ct => await context.Database.SqlQuery<Guid>($$"""
                    WITH RECURSIVE descendants AS (
                        SELECT id, ARRAY[id] AS path, 0 AS depth
                        FROM public.organizational_units
                        WHERE id = {{organizationalUnitId}}

                        UNION ALL

                        SELECT child.id, parent.path || child.id, parent.depth + 1
                        FROM public.organizational_units AS child
                        INNER JOIN descendants AS parent ON child.parent_id = parent.id
                        WHERE parent.depth < {{MaximumOrganizationalUnitHierarchyDepth}}
                          AND NOT (child.id = ANY(parent.path))
                    )
                    SELECT id AS "Value"
                    FROM descendants
                    """)
                .ToArrayAsync(ct),
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(10),
                LocalCacheExpiration = TimeSpan.FromMinutes(10)
            },
            tags: ["organizational-units"],
            cancellationToken: cancellationToken);

    private async Task<UserAuthorizationSnapshot> GetAuthorizationSnapshotAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await requestSnapshots.GetOrAdd(
            userId,
            id => new Lazy<Task<UserAuthorizationSnapshot>>(
                () => LoadAuthorizationSnapshotAsync(id, cancellationToken),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private async Task<UserAuthorizationSnapshot> LoadAuthorizationSnapshotAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        long authorizationVersion = await authorizationVersionProvider.GetCurrentAsync(cancellationToken);
        var policyMarker = await context.AuthorizationPolicyVersions
            .AsNoTracking()
            .Where(marker => marker.IsActive)
            .Select(marker => new { marker.ActiveVocabulary, marker.ConcurrencyToken })
            .SingleAsync(cancellationToken);

        return await GetOrCreateAsync(
            $"auth:user-snapshot:{userId}:v{authorizationVersion}:p{policyMarker.ConcurrencyToken}:{policyMarker.ActiveVocabulary}",
            "user_snapshot",
            async ct =>
            {
                // One SQL statement gives assignment and grants the same PostgreSQL MVCC snapshot.
                // Assignment remains present for suspended users (session/scope semantics); grants
                // are empty unless the user is active and the policy vocabulary is enabled.
                List<AuthorizationSnapshotRow> rows = await context.Database
                    .SqlQueryRaw<AuthorizationSnapshotRow>("""
                        SELECT a.id AS "assignment_id",
                               a.user_id AS "user_id",
                               a.role_id AS "role_id",
                               a.scope_type AS "assignment_scope_type",
                               a.scope_id AS "scope_id",
                               p.code AS "permission_code",
                               a.scope_type AS "grant_scope_type",
                               a.scope_id AS "grant_scope_id"
                        FROM public.user_role_scopes AS a
                        LEFT JOIN public.users AS u
                          ON u.id = a.user_id AND u.status = 'Active'
                        LEFT JOIN public.role_allowed_scope_types AS ras
                          ON ras.role_id = a.role_id AND ras.scope_type = a.scope_type
                        LEFT JOIN public.role_permissions AS rp ON rp.role_id = a.role_id
                        LEFT JOIN public.permissions AS p
                          ON p.id = rp.permission_id
                         AND u.id IS NOT NULL
                         AND ras.role_id IS NOT NULL
                         AND p.code = ANY ({0})
                         AND EXISTS (
                             SELECT 1 FROM public.permission_allowed_scope_types AS pas
                             WHERE pas.permission_id = rp.permission_id
                               AND pas.scope_type = a.scope_type)
                         AND EXISTS (
                             SELECT 1 FROM public.authorization_policy_versions AS marker
                             WHERE marker.is_active AND marker.active_vocabulary = 'dotted-v1')
                        WHERE a.user_id = {1} AND a.scope_type <> 'OrganizationalUnit'
                        """, PermissionVocabulary.DottedV1Codes, userId)
                    .ToListAsync(ct);

                AuthorizationSnapshotRow? first = rows.FirstOrDefault();
                UserAuthorizationAssignment? assignment = first is null
                    ? null
                    : new UserAuthorizationAssignment(first.AssignmentId, first.UserId, first.RoleId,
                        Enum.Parse<ScopeType>(first.AssignmentScopeType, ignoreCase: false), first.ScopeId);
                UserPermissionScopeGrant[] grants = rows
                    .Where(row => row.PermissionCode is not null)
                    .Select(row => new UserPermissionScopeGrant(
                        row.PermissionCode!, Enum.Parse<ScopeType>(row.GrantScopeType, ignoreCase: false), row.GrantScopeId))
                    .Distinct()
                    .ToArray();
                return new UserAuthorizationSnapshot(assignment, grants);
            },
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(10),
                LocalCacheExpiration = TimeSpan.FromMinutes(10)
            },
            tags: [$"user:{userId}", "auth-roles"],
            cancellationToken: cancellationToken);
    }

    private async Task<T> GetOrCreateAsync<T>(
        string cacheKey,
        string keyType,
        Func<CancellationToken, Task<T>> factory,
        HybridCacheEntryOptions options,
        IEnumerable<string> tags,
        CancellationToken cancellationToken)
    {
        AuthorizationCacheCoalescingTracker.CacheLookup lookup = coalescingTracker.Begin(cacheKey, keyType);

        try
        {
            return await hybridCache.GetOrCreateAsync(
                cacheKey,
                async ct =>
                {
                    coalescingTracker.RecordFactoryExecution(lookup);
                    AuthorizationCacheMetrics.RecordMiss(keyType);
                    return await factory(ct);
                },
                options,
                tags,
                cancellationToken);
        }
        finally
        {
            coalescingTracker.Complete(lookup);
        }
    }

    private sealed record UserPermissionScopeGrant(
        string PermissionCode,
        ScopeType ScopeType,
        Guid? ScopeId);

    private sealed record UserAuthorizationSnapshot(
        UserAuthorizationAssignment? Assignment,
        IReadOnlyList<UserPermissionScopeGrant> Grants);

    private sealed record AuthorizationSnapshotRow(
        Guid AssignmentId,
        Guid UserId,
        Guid RoleId,
        string AssignmentScopeType,
        Guid? ScopeId,
        string? PermissionCode,
        string GrantScopeType,
        Guid? GrantScopeId);
}
