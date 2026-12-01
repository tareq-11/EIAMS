using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Application.MaterialUnitConversions.GetByMaterial;
using Domain.MaterialUnitConversions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialUnitConversions.GetById;

internal sealed class GetMaterialUnitConversionByIdQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialUnitConversionByIdQuery, MaterialUnitConversionResponse>
{
    public async Task<Result<MaterialUnitConversionResponse>> Handle(
        GetMaterialUnitConversionByIdQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<MaterialUnitConversionResponse>(MaterialUnitConversionErrors.Forbidden);
        }

        IQueryable<Guid> visibleMaterials = CatalogReadVisibility.Apply(context.Materials, context, scope).Select(material => material.Id);
        MaterialUnitConversionResponse? conversion = await context.MaterialUnitConversions
            .AsNoTracking()
            .Where(c => c.MaterialId == query.MaterialId && visibleMaterials.Contains(c.MaterialId) && c.Id == query.ConversionId &&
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
            .SingleOrDefaultAsync(cancellationToken);

        if (conversion is null)
        {
            return Result.Failure<MaterialUnitConversionResponse>(
                MaterialUnitConversionErrors.NotFound(query.ConversionId));
        }

        return conversion;
    }
}
