namespace Application.StockMovements.GetList;

/// <summary>
/// The sortable fields of <see cref="StockMovementResponse"/> (D-INV-READ-01). The name is the
/// contract value; the default is <see cref="PostedAt"/> descending.
/// </summary>
public enum StockMovementSortField
{
    PostedAt,
    WarehouseDisplayName,
    MaterialDisplayName,
    MovementType,
    QuantityDelta
}