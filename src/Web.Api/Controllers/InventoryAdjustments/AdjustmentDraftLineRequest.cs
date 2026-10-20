namespace Web.Api.Controllers.InventoryAdjustments;

/// <summary>One line of the POST/PUT /api/v1/adjustments full-draft wire payload.</summary>
public sealed record AdjustmentDraftLineRequest(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] decimal QuantityDelta,
    [property: JsonRequired] string Reason,
    Guid? AssetId = null,
    Guid? AdjustmentLineId = null);
