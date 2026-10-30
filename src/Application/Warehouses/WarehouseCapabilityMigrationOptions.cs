namespace Application.Warehouses;

/// <summary>
/// Controls the staged replacement of the legacy warehouse stock-eligibility flag.
/// The default is compatibility mode; enabling operation-capability mode is gated
/// on a reviewed read-only data preflight.
/// </summary>
public sealed class WarehouseCapabilityMigrationOptions
{
    public const string SectionName = "WarehouseCapabilityMigration";

    /// <summary>
    /// When true, active warehouses use operation-specific capability checks instead
    /// of the legacy <c>CanHoldStock</c> guard. Defaults to false until preflight review.
    /// </summary>
    public bool UseOperationCapabilities { get; set; }
}
