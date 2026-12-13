using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Materials.GetList;
using Domain.Common;

namespace Application.WarehouseDocuments.SearchCreationMaterials;

public enum WarehouseDocumentCreationFlow
{
    CompleteDraft,
    Adjustment
}

public sealed record CreationMaterialSearchQuery(
    /// <summary>For transfers, this is the selected source warehouse; destination eligibility is checked at submit/post.</summary>
    Guid WarehouseId,
    DocumentType DocumentType,
    WarehouseDocumentCreationFlow CreationFlow,
    int Page,
    int PageSize,
    string? Search)
    : IQuery<PagedResult<MaterialResponse>>;

public sealed record RecheckCreationMaterialsQuery(
    Guid WarehouseId,
    DocumentType DocumentType,
    WarehouseDocumentCreationFlow CreationFlow,
    IReadOnlyList<Guid> MaterialIds)
    : IQuery<IReadOnlyList<MaterialResponse>>;
