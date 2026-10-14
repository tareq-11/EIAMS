using Domain.Common;
using SharedKernel;

namespace Domain.WarehouseDocuments;

/// <summary>
/// Raised when a previously initialized warehouse's initialization is reversed.
/// </summary>
public sealed record WarehouseInitializationReversedDomainEvent(
    Guid StateId,
    Guid WarehouseId,
    Guid? SourceDocumentId,
    DateTime ReversedAtUtc) : IDomainEvent;