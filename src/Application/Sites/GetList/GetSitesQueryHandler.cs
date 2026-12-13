using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Sites.GetList;

internal sealed class GetSitesQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetSitesQuery, PagedResult<SiteResponse>>
{
    public async Task<Result<PagedResult<SiteResponse>>> Handle(
        GetSitesQuery query,
        CancellationToken cancellationToken)
    {
        // A caller can never widen this set with query parameters. Enterprise remains
        // organization-wide (the organizationId filter selects the current organization); Site and
        // Warehouse grants are bound to one site by the authorization service.
        SitePermissionScope access = await scopeAuthorizationService.GetSitePermissionScopeAsync(
            userContext.UserId,
            PermissionCodes.Sites.View,
            cancellationToken);

        Guid[] allowedSiteIds = access.SiteIds.ToArray();

        string? normalizedSearch = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        PagedResult<SiteResponse> sites = await context.Sites
            .Where(s => access.HasEnterpriseAccess || allowedSiteIds.Contains(s.Id))
            .Where(s => query.OrganizationId == null || s.OrganizationId == query.OrganizationId)
            .Where(s => query.Status == null || s.Status == query.Status)
            .Where(s => normalizedSearch == null ||
#pragma warning disable CA1304, CA1311 // Translated by EF Core to the database UPPER function.
                        EF.Functions.Like(s.Name.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                        EF.Functions.Like(s.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                        s.Location != null &&
                        EF.Functions.Like(s.Location.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
            )
            .Select(s => new SiteResponse
            {
                Id = s.Id,
                OrganizationId = s.OrganizationId,
                Name = s.Name,
                Code = s.Code,
                Location = s.Location,
                GovernorateCode = s.GovernorateCode,
                Status = s.Status.ToString()
            })
            .OrderBy(s => s.Name)
            .ThenBy(s => s.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return sites;
    }
}
