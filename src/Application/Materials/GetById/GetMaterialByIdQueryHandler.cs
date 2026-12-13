using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.Materials;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Materials.GetById;

internal sealed class GetMaterialByIdQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialByIdQuery, MaterialResponse>
{
    public async Task<Result<MaterialResponse>> Handle(GetMaterialByIdQuery query, CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<MaterialResponse>(MaterialErrors.Forbidden);
        }

        IQueryable<Guid> visibleDomainIds = CatalogReadVisibility.VisibleDomainIds(context, scope);
        MaterialResponse? material = await (
                from m in context.Materials.AsNoTracking()
                where m.Id == query.MaterialId
                join family in context.MaterialFamilies.AsNoTracking() on m.FamilyId equals family.Id
                join category in context.MaterialCategories.AsNoTracking() on family.CategoryId equals category.Id
                join domain in context.MaterialDomains.AsNoTracking() on category.MaterialDomainId equals domain.Id
                join unit in context.UnitsOfMeasure.AsNoTracking() on m.BaseUnitId equals unit.Id
                where visibleDomainIds.Contains(domain.Id)
                select new MaterialResponse
                {
                    Id = m.Id,
                    FamilyId = m.FamilyId,
                    NameAr = m.NameAr,
                    NameEn = m.NameEn,
                    Code = m.Code,
                    MaterialKind = m.MaterialKind.ToString(),
                    TrackingType = m.TrackingType.ToString(),
                    HasExpiry = m.HasExpiry,
                    RequiresAssetNumber = MaterialClassification.RequiresAssetNumber(m.MaterialKind),
                    CatalogVersion = m.CatalogVersion,
                    Attributes = m.Attributes,
                    Status = m.Status.ToString(),
                    MaterialDomainId = domain.Id,
                    MaterialDomainName = domain.Name,
                    BaseUnitId = unit.Id,
                    BaseUnitSymbol = unit.Symbol
                })
                .SingleOrDefaultAsync(cancellationToken);

        if (material is null)
        {
            return Result.Failure<MaterialResponse>(MaterialErrors.NotFound(query.MaterialId));
        }

        return material;
    }
}
