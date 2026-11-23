using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Application.Organizations;

/// <summary>
/// Resolves the Organization records a caller may read. An Enterprise assignment sees every
/// organization; a Site or Warehouse assignment sees only the organization that owns the bound
/// site. A caller without organization.view, or without a usable assignment, sees none.
/// <para>
/// Returns <see langword="null"/> for "no restriction" (Enterprise) and an empty array for
/// "no records" — the same convention the other System Setup list scopes use.
/// </para>
/// </summary>
internal static class OrganizationReadScope
{
    public static async Task<Guid[]?> ResolveAsync(
        IApplicationDbContext context,
        IScopeAuthorizationService authorization,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (!await authorization.HasPermissionAsync(
                userId, PermissionCodes.Organizations.View, cancellationToken))
        {
            return [];
        }

        UserAuthorizationAssignment? assignment = await authorization.GetUserAssignmentAsync(
            userId, cancellationToken);

        if (assignment is null)
        {
            return [];
        }

        switch (assignment.ScopeType)
        {
            case ScopeType.Enterprise:
                return null;

            case ScopeType.Site when assignment.ScopeId is Guid siteId:
                Guid? organizationId = await context.Sites
                    .AsNoTracking()
                    .Where(site => site.Id == siteId)
                    .Select(site => (Guid?)site.OrganizationId)
                    .SingleOrDefaultAsync(cancellationToken);
                return organizationId.HasValue ? [organizationId.Value] : [];

            case ScopeType.Warehouse when assignment.ScopeId is Guid warehouseId:
                Guid? warehouseOrganizationId = await (
                    from warehouse in context.Warehouses.AsNoTracking()
                    join site in context.Sites.AsNoTracking() on warehouse.SiteId equals site.Id
                    where warehouse.Id == warehouseId
                    select (Guid?)site.OrganizationId)
                    .SingleOrDefaultAsync(cancellationToken);
                return warehouseOrganizationId.HasValue ? [warehouseOrganizationId.Value] : [];

            default:
                return [];
        }
    }
}
