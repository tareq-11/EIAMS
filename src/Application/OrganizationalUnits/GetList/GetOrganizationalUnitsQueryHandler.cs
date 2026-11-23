using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Domain.Common;
using Domain.OrganizationalUnits;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.OrganizationalUnits.GetList;

internal sealed class GetOrganizationalUnitsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetOrganizationalUnitsQuery, PagedResult<OrganizationalUnitResponse>>
{
    public async Task<Result<PagedResult<OrganizationalUnitResponse>>> Handle(
        GetOrganizationalUnitsQuery query,
        CancellationToken cancellationToken)
    {
        UserAuthorizationAssignment? assignment = await scopeAuthorizationService.GetUserAssignmentAsync(
            userContext.UserId,
            cancellationToken);

        // null means "no site restriction"; an empty array means "no units".
        Guid[]? allowedSiteIds = [];
        bool includeInactive = false;

        if (assignment is not null)
        {
            switch (assignment.ScopeType)
            {
                case ScopeType.Enterprise:
                    allowedSiteIds = null;
                    includeInactive = true;
                    break;

                case ScopeType.Site:
                    SitePermissionScope siteScope = await scopeAuthorizationService.GetSitePermissionScopeAsync(
                        userContext.UserId,
                        PermissionCodes.OrganizationalUnits.View,
                        cancellationToken);

                    if (siteScope.HasEnterpriseAccess)
                    {
                        allowedSiteIds = null;
                        includeInactive = true;
                    }
                    else
                    {
                        allowedSiteIds = siteScope.SiteIds.ToArray();
                        includeInactive = true;
                    }

                    break;

                case ScopeType.Warehouse:
                    WarehousePermissionScope warehouseScope =
                        await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                            userContext.UserId,
                            PermissionCodes.OrganizationalUnits.View,
                            cancellationToken);

                    if (warehouseScope.HasEnterpriseAccess)
                    {
                        allowedSiteIds = null;
                        includeInactive = true;
                    }
                    else
                    {
                        // Warehouse-scoped viewers see the Active units of the site their
                        // warehouses belong to, never Inactive units.
                        allowedSiteIds = await context.Warehouses
                            .AsNoTracking()
                            .Where(warehouse => warehouseScope.WarehouseIds.Contains(warehouse.Id))
                            .Select(warehouse => warehouse.SiteId)
                            .Distinct()
                            .ToArrayAsync(cancellationToken);
                        includeInactive = false;
                    }

                    break;
            }
        }

        // Search is an AND filter applied INSIDE the authorized site set below; it can only
        // narrow the scope result, never widen it.
        string? normalizedSearch = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        IQueryable<OrganizationalUnit> source = context.OrganizationalUnits;

        if (allowedSiteIds is not null)
        {
            source = source.Where(unit => allowedSiteIds.Contains(unit.SiteId));
        }

        if (!includeInactive)
        {
            source = source.Where(unit => unit.Status == Status.Active);
        }

        // Caller-supplied filters only narrow the display policy above.
        PagedResult<OrganizationalUnitResponse> units = await source
            .Where(unit => query.SiteId == null || unit.SiteId == query.SiteId)
            .Where(unit => query.ParentId == null || unit.ParentId == query.ParentId)
            .Where(unit => query.Status == null || unit.Status == query.Status)
            .Where(unit => normalizedSearch == null ||
#pragma warning disable CA1304, CA1311 // Translated by EF Core to the database UPPER function.
                           EF.Functions.Like(unit.Name.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                           EF.Functions.Like(unit.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
            )
            .Select(unit => new OrganizationalUnitResponse
            {
                Id = unit.Id,
                SiteId = unit.SiteId,
                ParentId = unit.ParentId,
                Name = unit.Name,
                Code = unit.Code,
                UnitType = OrganizationalUnitTypes.ToArabic(unit.UnitType),
                Status = unit.Status.ToString()
            })
            .OrderBy(unit => unit.Name)
            .ThenBy(unit => unit.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return units;
    }
}
