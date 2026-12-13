using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.MaterialFamilies;
using SharedKernel;

namespace Application.MaterialFamilies.GetList;

internal sealed class GetMaterialFamiliesQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialFamiliesQuery, PagedResult<MaterialFamilyResponse>>
{
    public async Task<Result<PagedResult<MaterialFamilyResponse>>> Handle(
        GetMaterialFamiliesQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<PagedResult<MaterialFamilyResponse>>(MaterialFamilyErrors.Forbidden);
        }

        PagedResult<MaterialFamilyResponse> families = await CatalogReadVisibility.Apply(context.MaterialFamilies, context, scope)
            .Where(f => query.CategoryId == null || f.CategoryId == query.CategoryId)
            .Where(f => query.Status == null || f.Status == query.Status)
            .Select(f => new MaterialFamilyResponse
            {
                Id = f.Id,
                CategoryId = f.CategoryId,
                Name = f.Name,
                Code = f.Code,
                Status = f.Status.ToString()
            })
            .OrderBy(f => f.Name)
            .ThenBy(f => f.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return families;
    }
}
