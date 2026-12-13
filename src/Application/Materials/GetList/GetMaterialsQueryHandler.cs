using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.Materials;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Materials.GetList;

internal sealed class GetMaterialsQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialsQuery, PagedResult<MaterialResponse>>
{
    public async Task<Result<PagedResult<MaterialResponse>>> Handle(
        GetMaterialsQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(MaterialErrors.Forbidden);
        }

        string? search = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);
        IQueryable<Guid> visibleDomainIds = CatalogReadVisibility.VisibleDomainIds(context, scope);
        PagedResult<MaterialResponse> materials = await (
                from m in context.Materials
                where query.FamilyId == null || m.FamilyId == query.FamilyId
                where query.Status == null || m.Status == query.Status
                join family in context.MaterialFamilies on m.FamilyId equals family.Id
                join category in context.MaterialCategories on family.CategoryId equals category.Id
                join domain in context.MaterialDomains on category.MaterialDomainId equals domain.Id
                join unit in context.UnitsOfMeasure on m.BaseUnitId equals unit.Id
                where visibleDomainIds.Contains(domain.Id)
                where query.MaterialDomainId == null || domain.Id == query.MaterialDomainId
#pragma warning disable CA1304, CA1311 // Translated by EF Core into SQL UPPER.
                where search == null ||
                    EF.Functions.Like(m.NameAr.ToUpper(), search, SqlLikePattern.EscapeCharacter) ||
                    EF.Functions.Like(m.Code.ToUpper(), search, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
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
            .OrderBy(m => m.Code)
            .ThenBy(m => m.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return materials;
    }
}
