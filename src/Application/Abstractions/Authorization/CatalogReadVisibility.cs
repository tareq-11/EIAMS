using Application.Abstractions.Data;
using Domain.Common;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;

namespace Application.Abstractions.Authorization;

/// <summary>Composable SQL filters for catalog entities whose visibility follows domain capability.</summary>
public static class CatalogReadVisibility
{
    public static IQueryable<MaterialDomain> Apply(
        IQueryable<MaterialDomain> query,
        IApplicationDbContext context,
        CatalogReadScope scope)
    {
        IQueryable<Guid> visibleDomainIds = VisibleDomainIds(context, scope);
        return query.Where(domain => visibleDomainIds.Contains(domain.Id));
    }

    public static IQueryable<MaterialCategory> Apply(
        IQueryable<MaterialCategory> query,
        IApplicationDbContext context,
        CatalogReadScope scope)
    {
        IQueryable<Guid> visibleDomainIds = VisibleDomainIds(context, scope);
        return query.Where(category => visibleDomainIds.Contains(category.MaterialDomainId));
    }

    public static IQueryable<MaterialFamily> Apply(
        IQueryable<MaterialFamily> query,
        IApplicationDbContext context,
        CatalogReadScope scope)
    {
        IQueryable<Guid> visibleDomainIds = VisibleDomainIds(context, scope);
        return query.Where(family => context.MaterialCategories.Any(category =>
            category.Id == family.CategoryId && visibleDomainIds.Contains(category.MaterialDomainId)));
    }

    public static IQueryable<Material> Apply(
        IQueryable<Material> query,
        IApplicationDbContext context,
        CatalogReadScope scope)
    {
        IQueryable<Guid> visibleDomainIds = VisibleDomainIds(context, scope);
        return query.Where(material => context.MaterialFamilies.Any(family => family.Id == material.FamilyId &&
            context.MaterialCategories.Any(category => category.Id == family.CategoryId &&
                visibleDomainIds.Contains(category.MaterialDomainId))));
    }

    public static IQueryable<Guid> VisibleDomainIds(
        IApplicationDbContext context,
        CatalogReadScope scope)
    {
        if (scope.ScopeType == ScopeType.Enterprise)
        {
            return context.MaterialDomains.Select(domain => domain.Id);
        }

        IQueryable<Guid> warehouseIds = context.Warehouses
            .Where(warehouse => scope.ScopeType == ScopeType.Site
                ? warehouse.SiteId == scope.ScopeId
                : scope.ScopeType == ScopeType.Warehouse && warehouse.Id == scope.ScopeId)
            .Select(warehouse => warehouse.Id);

        return context.WarehouseCapabilities
            .Where(capability => capability.Status == Status.Active && warehouseIds.Contains(capability.WarehouseId))
            .Select(capability => capability.MaterialDomainId)
            .Distinct();
    }
}
