namespace Domain.Common;

/// <summary>
/// An operation a warehouse may be granted for a material domain via WarehouseCapabilityOperation
/// (D-CAP-01, PRD 10.4, D-OPEN-02).
/// </summary>
public enum OperationType
{
    Receiving,
    Issue,
    Transfer,
    Count,
    Return,
    Adjustment,
    /// <summary>
    /// One-time initial inventory initialization for a warehouse at the approved cut-off date
    /// (PRD §6.1, §6.10). Distinct from <see cref="Receiving"/>: post-opening inventory must use
    /// <see cref="Receiving"/>. Requires its own capability grant.
    /// </summary>
    Opening
}
