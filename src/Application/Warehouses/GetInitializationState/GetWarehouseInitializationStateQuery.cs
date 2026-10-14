using Application.Abstractions.Messaging;
using Domain.WarehouseDocuments;

namespace Application.Warehouses.GetInitializationState;

/// <summary>
/// Reads the explicit warehouse initialization state (D-OPEN-02, PRD §6.2, §6.4, §6.10).
/// </summary>
public sealed record GetWarehouseInitializationStateQuery(Guid WarehouseId)
    : IQuery<WarehouseInitializationStateResponse>;
