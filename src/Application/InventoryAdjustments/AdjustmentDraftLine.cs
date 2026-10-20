namespace Application.InventoryAdjustments;

/// <summary>
/// One line of a full-draft adjustment create/update payload
/// (POST/PUT /api/v1/adjustments). Material lines carry <see cref="QuantityDelta"/>;
/// disposal lines carry AssetId instead (quantityDelta is ignored for disposal).
/// </summary>
public sealed record AdjustmentDraftLine(
    Guid MaterialId,
    decimal QuantityDelta,
    string Reason,
    Guid? AssetId = null,
    Guid? AdjustmentLineId = null);
