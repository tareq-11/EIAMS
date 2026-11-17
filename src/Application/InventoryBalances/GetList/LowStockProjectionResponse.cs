namespace Application.InventoryBalances.GetList;

/// <summary>
/// Server-owned low-stock projection: the threshold alert for a balance, resolved from the matching
/// warehouse material setting in the same read snapshot.
/// </summary>
public sealed record LowStockProjectionResponse(LowStockState State, decimal? ThresholdQuantity);