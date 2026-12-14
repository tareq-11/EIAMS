using System.Text.Json.Serialization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.Repair;
using Domain.InventoryBalances;

namespace Application.InventoryBalances.RepairBalances;

public sealed record RepairInventoryBalancesCommand(
    [property: JsonRequired] IReadOnlyList<RepairInventoryBalanceItem> Items,
    [property: JsonRequired] string? Reason,
    bool Confirmed) : ICommand<InventoryBalanceRepairResult>;

public sealed record RepairInventoryBalanceItem(
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] InventoryBalanceMismatchKind Kind,
    decimal? ExpectedCachedQuantity,
    int? ExpectedRowVersion,
    [property: JsonRequired] decimal ExpectedLedgerQuantity);
