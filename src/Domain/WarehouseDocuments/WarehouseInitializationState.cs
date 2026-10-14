using SharedKernel;

namespace Domain.WarehouseDocuments;

/// <summary>
/// Captures the explicit, auditable initialization-completion state for a warehouse (PRD §6.2,
/// §6.10, D-OPEN-02).
/// </summary>
/// <remarks>
/// <para>
/// Distinct from the per-material <c>ix_stock_movements_initial_opening_once</c> partial
/// unique constraint. The constraint proves "no second positive Opening movement will be
/// accepted"; this row proves "the warehouse's initialization step has been completed, even
/// if it produced zero Opening movements" (zero-stock initialization).
/// </para>
/// <para>
/// At most one row per <see cref="WarehouseId"/>; the unique index is enforced at the DB
/// level. A failed transaction cannot leave a row behind: this entity is written in the
/// same EF transaction as the Opening document posting, so a rollback removes it.
/// </para>
/// <para>
/// Idempotency against retry: if a posting transaction succeeds but the network response
/// is lost, a retry will fail with the unique-key conflict on this table — the row already
/// exists, but the Opening movements are also already persisted; no duplicate stock, asset,
/// or initialization state is produced.
/// </para>
/// </remarks>
public sealed class WarehouseInitializationState : Entity, IAuditableEntity
{
    /// <summary>Maximum length of the source-document number column.</summary>
    public const int SourceDocumentNumberMaxLength = 100;

    private WarehouseInitializationState()
    {
    }

    public Guid WarehouseId { get; private set; }

    /// <summary>
    /// The Opening document that completed the initialization. Null until the first posting
    /// succeeds. After a reversal, the document reference is preserved (history); only the
    /// <see cref="Status"/> reverts.
    /// </summary>
    public Guid? SourceDocumentId { get; private set; }

    /// <summary>
    /// The cut-off date the inventory represents (PRD §6.4). Independent of the posting
    /// timestamp; reports and history surface this as the date the physical inventory was
    /// measured.
    /// </summary>
    public DateOnly AsOfDate { get; private set; }

    /// <summary>
    /// True iff the initialization produced zero positive Opening movements. False when the
    /// warehouse had physical inventory at cut-off. Both paths are explicit and auditable.
    /// </summary>
    public bool IsZeroStock { get; private set; }

    /// <summary>The lifecycle status of the initialization step.</summary>
    public InitializationStatus Status { get; private set; }

    /// <summary>UTC timestamp when the initialization was completed.</summary>
    public DateTime InitializedAtUtc { get; private set; }

    /// <summary>UTC timestamp of the reversal, if any.</summary>
    public DateTime? ReversedAtUtc { get; private set; }

    /// <summary>User who completed the initialization.</summary>
    public Guid? InitializedBy { get; private set; }

    /// <summary>User who reversed the initialization, if any.</summary>
    public Guid? ReversedBy { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }

    /// <summary>
    /// Optimistic-concurrency token. Bumped on every domain mutation; the application layer
    /// does not depend on it directly but EF Core uses it for change tracking.
    /// </summary>
    public int RowVersion { get; private set; }

    public static WarehouseInitializationState RecordInitial(
        Guid warehouseId,
        Guid sourceDocumentId,
        DateOnly asOfDate,
        bool isZeroStock,
        DateTime initializedAtUtc,
        Guid? initializedBy)
    {
        var state = new WarehouseInitializationState
        {
            Id = Guid.NewGuid(),
            WarehouseId = warehouseId,
            SourceDocumentId = sourceDocumentId,
            AsOfDate = asOfDate,
            IsZeroStock = isZeroStock,
            Status = InitializationStatus.Initialized,
            InitializedAtUtc = initializedAtUtc,
            InitializedBy = initializedBy
        };

        state.Raise(new WarehouseInitializationRecordedDomainEvent(
            state.Id,
            warehouseId,
            sourceDocumentId,
            asOfDate,
            isZeroStock,
            initializedAtUtc));

        return state;
    }

    /// <summary>
    /// Records a zero-stock initialization (PRD §6.10). No source document is required
    /// because the warehouse had no physical inventory to declare; the state row alone
    /// proves the warehouse has been initialized.
    /// </summary>
    public static WarehouseInitializationState RecordZeroStock(
        Guid warehouseId,
        DateOnly asOfDate,
        DateTime initializedAtUtc,
        Guid? initializedBy)
    {
        var state = new WarehouseInitializationState
        {
            Id = Guid.NewGuid(),
            WarehouseId = warehouseId,
            SourceDocumentId = null,
            AsOfDate = asOfDate,
            IsZeroStock = true,
            Status = InitializationStatus.Initialized,
            InitializedAtUtc = initializedAtUtc,
            InitializedBy = initializedBy
        };

        state.Raise(new WarehouseInitializationRecordedDomainEvent(
            state.Id,
            warehouseId,
            null,
            asOfDate,
            true,
            initializedAtUtc));

        return state;
    }

    public Result MarkReversed(DateTime reversedAtUtc, Guid? reversedBy)
    {
        if (Status != InitializationStatus.Initialized)
        {
            return Result.Failure(WarehouseInitializationStateErrors.AlreadyReversed(Id, Status));
        }

        Status = InitializationStatus.Reversed;
        ReversedAtUtc = reversedAtUtc;
        ReversedBy = reversedBy;
        RowVersion++;

        Raise(new WarehouseInitializationReversedDomainEvent(
            Id,
            WarehouseId,
            SourceDocumentId,
            reversedAtUtc));

        return Result.Success();
    }
}

/// <summary>
/// Lifecycle states of <see cref="WarehouseInitializationState"/>.
/// </summary>
public enum InitializationStatus
{
    /// <summary>The initialization step has been completed (with positive or zero stock).</summary>
    Initialized,

    /// <summary>
    /// The initialization step was reversed. Re-initialization is not permitted by the
    /// default policy (PRD §6.2); a compensating Adjustment or new Receiving flow must be
    /// used to recover the warehouse state.
    /// </summary>
    Reversed
}