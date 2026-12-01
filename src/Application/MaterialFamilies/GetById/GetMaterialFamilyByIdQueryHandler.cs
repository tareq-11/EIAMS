using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.MaterialFamilies;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialFamilies.GetById;

internal sealed class GetMaterialFamilyByIdQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialFamilyByIdQuery, MaterialFamilyResponse>
{
    public async Task<Result<MaterialFamilyResponse>> Handle(
        GetMaterialFamilyByIdQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<MaterialFamilyResponse>(MaterialFamilyErrors.Forbidden);
        }

        MaterialFamilyResponse? family = await CatalogReadVisibility.Apply(context.MaterialFamilies.AsNoTracking(), context, scope)
                .Where(f => f.Id == query.MaterialFamilyId)
                .Select(f => new MaterialFamilyResponse
                {
                    Id = f.Id,
                    CategoryId = f.CategoryId,
                    Name = f.Name,
                    Code = f.Code,
                    Status = f.Status.ToString()
                })
                .SingleOrDefaultAsync(cancellationToken);

        if (family is null)
        {
            return Result.Failure<MaterialFamilyResponse>(MaterialFamilyErrors.NotFound(query.MaterialFamilyId));
        }

        return family;
    }
}
