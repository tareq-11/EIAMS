using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using SharedKernel;

namespace Application.MaterialDomains.GetList;

internal sealed class GetMaterialDomainsQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialDomainsQuery, PagedResult<MaterialDomainResponse>>
{
    public async Task<Result<PagedResult<MaterialDomainResponse>>> Handle(
        GetMaterialDomainsQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<PagedResult<MaterialDomainResponse>>(Domain.MaterialDomains.MaterialDomainErrors.Forbidden);
        }

        PagedResult<MaterialDomainResponse> materialDomains = await CatalogReadVisibility.Apply(context.MaterialDomains, context, scope)
            .Where(d => query.Status == null || d.Status == query.Status)
            .Select(d => new MaterialDomainResponse
            {
                Id = d.Id,
                Name = d.Name,
                Code = d.Code,
                Status = d.Status.ToString()
            })
            .OrderBy(d => d.Name)
            .ThenBy(d => d.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return materialDomains;
    }
}
