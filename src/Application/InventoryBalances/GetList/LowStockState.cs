namespace Application.InventoryBalances.GetList;

/// <summary>
/// D-INV-READ-01 low-stock states projected onto every inventory balance read.
/// </summary>
public enum LowStockState
{
    Low,
    Sufficient,
    NotConfigured,
    Disabled
}