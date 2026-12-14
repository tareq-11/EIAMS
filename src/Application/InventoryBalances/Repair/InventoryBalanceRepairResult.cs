namespace Application.InventoryBalances.Repair;

public sealed record InventoryBalanceRepairResult(
    IReadOnlyList<InventoryBalanceRepairedItem> Items);

public sealed record InventoryBalanceRepairedItem(
    Guid WarehouseId,
    Guid MaterialId,
    decimal? BeforeQuantity,
    decimal AfterQuantity,
    int RowVersion);
