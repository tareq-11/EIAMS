using Application.InventoryBalances.Reconciliation;

namespace Application.InventoryBalances.Repair;

/// <summary>
/// Explicitly confirmed repair of a bounded set of previewed balance mismatches.
/// ActorId must be populated from the authenticated request context by the calling
/// command/handler; it is never accepted from an HTTP body.
/// </summary>
public sealed record InventoryBalanceRepairRequest(
    Guid ActorId,
    IReadOnlyList<InventoryBalanceRepairItem> Items,
    string? Reason,
    bool Confirmed)
{
    public const int MaximumItems = 200;
    public const int MaximumReasonLength = 500;

    public string? NormalizeAndValidate(out string? failure)
    {
        failure = null;
        if (ActorId == Guid.Empty)
        {
            failure = "Authenticated actor is required.";
        }
        else if (Items is null)
        {
            failure = "Repair items are required.";
        }
        else if (Items.Count is < 1 or > MaximumItems)
        {
            failure = $"Repair must contain between 1 and {MaximumItems} items.";
        }
        else if (!Confirmed)
        {
            failure = "Explicit confirmation is required.";
        }

        if (failure is not null)
        {
            return null;
        }

        string? reason = Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            failure = "Repair reason is required.";
        }
        else if (reason.Length > MaximumReasonLength)
        {
            failure = $"Repair reason must not exceed {MaximumReasonLength} characters.";
        }

        if (failure is not null)
        {
            return null;
        }

        IReadOnlyList<InventoryBalanceRepairItem> items = Items!;
        if (items.Any(item => item is null ||
                item.WarehouseId == Guid.Empty ||
                item.MaterialId == Guid.Empty ||
                item.ExpectedRowVersion is <= 0 ||
                item.ExpectedCachedQuantity is null && item.ExpectedRowVersion is not null ||
                item.ExpectedCachedQuantity is not null && item.ExpectedRowVersion is null ||
                !Enum.IsDefined(item.Kind)))
        {
            failure = "Repair item is invalid.";
        }
        else if (items.Select(item => (item.WarehouseId, item.MaterialId)).Distinct().Count() != items.Count)
        {
            failure = "Repair items must have unique inventory keys.";
        }
        else if (items.Select(item => item.WarehouseId).Distinct().Count() != 1)
        {
            failure = "A repair must be limited to one warehouse.";
        }

        return failure is null ? reason : null;
    }
}

public sealed record InventoryBalanceRepairItem(
    Guid WarehouseId,
    Guid MaterialId,
    InventoryBalanceMismatchKind Kind,
    decimal? ExpectedCachedQuantity,
    int? ExpectedRowVersion,
    decimal ExpectedLedgerQuantity);
