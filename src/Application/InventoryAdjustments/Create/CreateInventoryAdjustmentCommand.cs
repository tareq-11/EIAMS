using Application.Abstractions.Messaging;
using Domain.Common;

namespace Application.InventoryAdjustments.Create;

public sealed record CreateInventoryAdjustmentCommand(
    Guid WarehouseId,
    AdjustmentKind Purpose,
    Guid? CountId,
    string Reason,
    IReadOnlyList<AdjustmentDraftLine>? Lines) : ICommand<Guid>;
