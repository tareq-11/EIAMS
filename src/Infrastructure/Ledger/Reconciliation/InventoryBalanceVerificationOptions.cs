namespace Infrastructure.Ledger.Reconciliation;

/// <summary>
/// Configuration for the periodic read-only inventory-balance verification worker
/// (BAL-03 §6), bound from the <c>InventoryBalanceVerification</c> section and
/// validated at startup in DependencyInjection. Defaults are deliberately safe:
/// a daily cycle starting after a startup delay, so an application boot never
/// competes with the first verification pass. Setting <c>Enabled</c> to false
/// turns the worker off everywhere; it also never runs in the Testing
/// environment regardless of this setting.
/// </summary>
public sealed class InventoryBalanceVerificationOptions
{
    public const string SectionName = "InventoryBalanceVerification";

    public bool Enabled { get; init; } = true;

    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);

    /// <summary>Upper bound on per-item warning logs emitted by one cycle. Totals are exact regardless of this cap.</summary>
    public int MaximumLoggedFindingsPerCycle { get; init; } = 100;

    /// <summary>Warehouses per reconciler batch. Bounding the batch bounds each comparison statement and its runtime.</summary>
    public int WarehouseBatchSize { get; init; } = 50;

    /// <summary>
    /// Session advisory-lock key ensuring at most one verification cycle runs at
    /// a time across all application instances. Distinct from the polymorphic
    /// reference audit key (90421001) and the file-cleanup key (90421002).
    /// </summary>
    public int AdvisoryLockKey { get; init; } = 90_421_003;
}
