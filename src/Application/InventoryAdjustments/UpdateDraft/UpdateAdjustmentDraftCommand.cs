using Application.Abstractions.Messaging;

namespace Application.InventoryAdjustments.UpdateDraft;

public sealed record UpdateAdjustmentDraftCommand(
    Guid AdjustmentId,
    int RowVersion,
    string? Reason,
    IReadOnlyList<AdjustmentDraftLine> Lines) : ICommand<Guid>;
