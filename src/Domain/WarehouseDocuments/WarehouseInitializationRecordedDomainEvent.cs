using Domain.Common;
using SharedKernel;

namespace Domain.WarehouseDocuments;

/// <summary>
/// Raised when a warehouse's initialization state is recorded for the first time
/// (D-OPEN-02).
/// </summary>
public sealed record WarehouseInitializationRecordedDomainEvent(
    Guid StateId,
    Guid WarehouseId,
    Guid? SourceDocumentId,
    DateOnly AsOfDate,
    bool IsZeroStock,
    DateTime InitializedAtUtc) : IDomainEvent;