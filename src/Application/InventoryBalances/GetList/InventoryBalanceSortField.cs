namespace Application.InventoryBalances.GetList;

/// <summary>
/// D-INV-READ-01 contracted balance sort fields. An unknown field is rejected instead of falling
/// back to the default.
/// </summary>
public enum InventoryBalanceSortField
{
    WarehouseDisplayName,
    MaterialDisplayName,
    Quantity,
    LastUpdated
}