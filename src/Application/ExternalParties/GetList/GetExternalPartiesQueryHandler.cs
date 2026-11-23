using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.ExternalParties.GetList;

internal sealed class GetExternalPartiesQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetExternalPartiesQuery, PagedResult<ExternalPartyResponse>>
{
    public async Task<Result<PagedResult<ExternalPartyResponse>>> Handle(
        GetExternalPartiesQuery query,
        CancellationToken cancellationToken)
    {
        // An external party has no Site/Organization column of its own; it is an Enterprise-level
        // directory record, and its writes already require Enterprise-scoped organization.manage.
        // A narrower assignment therefore sees none — an empty page, never a 403 that leaks that
        // the directory exists.
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Organizations.View,
            ScopeType.Enterprise,
            scopeId: null,
            cancellationToken);

        if (!authorized)
        {
            return new PagedResult<ExternalPartyResponse>([], query.Page, query.PageSize, 0);
        }

        string? search = string.IsNullOrWhiteSpace(query.Search)
            ? null
            : query.Search.Trim().ToUpperInvariant();

        PagedResult<ExternalPartyResponse> parties = await context.ExternalParties
            .AsNoTracking()
            .Where(item => query.Status == null || item.Status == query.Status)
            .Where(item => search == null ||
                item.NormalizedNameAr.Contains(search) ||
                item.NormalizedCode != null && item.NormalizedCode.Contains(search))
            .OrderBy(item => item.NameAr)
            .ThenBy(item => item.Id)
            .ToPagedResultAsync(item => new ExternalPartyResponse(
                item.Id,
                item.NameAr,
                item.Code,
                item.ContactInfo,
                item.Notes,
                item.Status.ToString(),
                item.RowVersion,
                item.CreatedAtUtc,
                item.UpdatedAtUtc),
                query.Page,
                query.PageSize,
                cancellationToken);

        return parties;
    }
}
