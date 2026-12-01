using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.MaterialUnitConversions;
using SharedKernel;

namespace Application.MaterialUnitConversions.GetByMaterial;

internal sealed class GetMaterialUnitConversionsQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialUnitConversionsQuery, PagedResult<MaterialUnitConversionResponse>>
{
    public async Task<Result<PagedResult<MaterialUnitConversionResponse>>> Handle(
        GetMaterialUnitConversionsQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<PagedResult<MaterialUnitConversionResponse>>(MaterialUnitConversionErrors.Forbidden);
        }

        IQueryable<Guid> visibleMaterials = CatalogReadVisibility.Apply(context.Materials, context, scope).Select(material => material.Id);
        PagedResult<MaterialUnitConversionResponse> conversions = await context.MaterialUnitConversions
            .Where(c => c.MaterialId == query.MaterialId && visibleMaterials.Contains(c.MaterialId) &&
                        (query.IncludeArchived || c.Status == MaterialUnitConversionStatus.Active))
            .Select(c => new MaterialUnitConversionResponse
            {
                Id = c.Id,
                MaterialId = c.MaterialId,
                FromUnitId = c.FromUnitId,
                ToBaseUnitId = c.ToBaseUnitId,
                Factor = c.Factor,
                Status = c.Status,
                RowVersion = c.RowVersion
            })
            .OrderBy(c => c.FromUnitId)
            .ThenBy(c => c.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return conversions;
    }
}
