using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Sites.GetList;

internal sealed class GetSitesQueryHandler(
    IApplicationDbContext context)
    : IQueryHandler<GetSitesQuery, PagedResult<SiteResponse>>
{
    public async Task<Result<PagedResult<SiteResponse>>> Handle(
        GetSitesQuery query,
        CancellationToken cancellationToken)
    {
        string? normalizedSearch = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        PagedResult<SiteResponse> sites = await context.Sites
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
