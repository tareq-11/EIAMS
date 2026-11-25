using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;

namespace Application.MaterialUnitConversions.GetByMaterial;

public sealed record GetMaterialUnitConversionsQuery(Guid MaterialId, int Page, int PageSize, bool IncludeArchived = false)
    : IQuery<PagedResult<MaterialUnitConversionResponse>>;
