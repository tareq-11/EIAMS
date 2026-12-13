using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Materials.GetList;

namespace Application.WarehouseDocuments.SearchDraftMaterials;

public sealed record SearchDraftMaterialsQuery(
    Guid DocumentId,
    int Page,
    int PageSize,
    string? Search)
    : IQuery<PagedResult<MaterialResponse>>;
