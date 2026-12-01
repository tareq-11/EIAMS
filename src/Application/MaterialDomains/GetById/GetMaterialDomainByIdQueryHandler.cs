using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.MaterialDomains;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialDomains.GetById;

internal sealed class GetMaterialDomainByIdQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialDomainByIdQuery, MaterialDomainResponse>
{
    public async Task<Result<MaterialDomainResponse>> Handle(
        GetMaterialDomainByIdQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<MaterialDomainResponse>(Domain.MaterialDomains.MaterialDomainErrors.Forbidden);
        }

        MaterialDomainResponse? materialDomain = await CatalogReadVisibility.Apply(context.MaterialDomains.AsNoTracking(), context, scope)
                .Where(d => d.Id == query.MaterialDomainId)
                .Select(d => new MaterialDomainResponse
                {
                    Id = d.Id,
                    Name = d.Name,
                    Code = d.Code,
                    Status = d.Status.ToString()
                })
                .SingleOrDefaultAsync(cancellationToken);

        if (materialDomain is null)
        {
            return Result.Failure<MaterialDomainResponse>(MaterialDomainErrors.NotFound(query.MaterialDomainId));
        }

        return materialDomain;
    }
}
