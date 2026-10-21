using Domain.Common;
using SharedKernel;

namespace Domain.InventoryCounts;

public sealed class InventoryCount : Entity, IAuditableEntity
{
    private InventoryCount() { }

    public Guid WarehouseId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public InventoryCountType CountType { get; private set; }
    public InventoryCountScopeType ScopeType { get; private set; }
    public Guid? ScopeMaterialDomainId { get; private set; }
    public FreezePolicy FreezePolicy { get; private set; }
    public string? FreezePolicyReason { get; private set; }
    public InventoryCountStatus Status { get; private set; }
    public string? AbortReason { get; private set; }
    public DateTime PlannedAtUtc { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public DateTime? AbortedAtUtc { get; private set; }
    public int RowVersion { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }

    public static Result<InventoryCount> Plan(
        Guid id,
        Guid warehouseId,
        Guid createdByUserId,
        InventoryCountType countType,
        InventoryCountScopeType scopeType,
        Guid? scopeMaterialDomainId,
        FreezePolicy freezePolicy,
        DateTime plannedAtUtc,
        string? freezePolicyReason = null)
    {
        if (id == Guid.Empty || warehouseId == Guid.Empty || createdByUserId == Guid.Empty)
        {
            return Result.Failure<InventoryCount>(InventoryCountErrors.IdentityRequired);
        }

        if (!Enum.IsDefined(countType))
        {
            return Result.Failure<InventoryCount>(InventoryCountErrors.InvalidType);
        }

        if (!Enum.IsDefined(scopeType))
        {
            return Result.Failure<InventoryCount>(InventoryCountErrors.InvalidScope);
        }

        if (!Enum.IsDefined(freezePolicy))
        {
            return Result.Failure<InventoryCount>(InventoryCountErrors.InvalidFreezePolicy);
        }

        Result freezePolicyValidation = ValidateFreezePolicy(freezePolicy, freezePolicyReason);
        if (freezePolicyValidation.IsFailure)
        {
            return Result.Failure<InventoryCount>(freezePolicyValidation.Error);
        }

        bool validScopeReference = scopeType == InventoryCountScopeType.MaterialDomain
            ? scopeMaterialDomainId is not null && scopeMaterialDomainId != Guid.Empty
            : scopeMaterialDomainId is null;

        if (!validScopeReference)
        {
            return Result.Failure<InventoryCount>(InventoryCountErrors.ScopeReferenceInvalid);
        }

        var count = new InventoryCount
        {
            Id = id,
            WarehouseId = warehouseId,
            CreatedByUserId = createdByUserId,
            CountType = countType,
            ScopeType = scopeType,
            ScopeMaterialDomainId = scopeMaterialDomainId,
            FreezePolicy = freezePolicy,
            FreezePolicyReason = NormalizeFreezePolicyReason(freezePolicy, freezePolicyReason),
            Status = InventoryCountStatus.Planned,
            PlannedAtUtc = plannedAtUtc,
            RowVersion = 1
        };

        count.Raise(new InventoryCountPlannedDomainEvent(id, warehouseId));
        return count;
    }

    public Result Start(DateTime atUtc) => Transition(
        InventoryCountStatus.Planned,
        InventoryCountStatus.InProgress,
        atUtc,
        PlannedAtUtc,
        () => StartedAtUtc = atUtc,
        new InventoryCountStartedDomainEvent(Id, WarehouseId));

    public Result Complete(DateTime atUtc) => Transition(
        InventoryCountStatus.InProgress,
        InventoryCountStatus.Completed,
        atUtc,
        StartedAtUtc,
        () => CompletedAtUtc = atUtc,
        new InventoryCountCompletedDomainEvent(Id));

    public Result Close(DateTime atUtc) => Transition(
        InventoryCountStatus.Completed,
        InventoryCountStatus.Closed,
        atUtc,
        CompletedAtUtc,
        () => ClosedAtUtc = atUtc,
        new InventoryCountClosedDomainEvent(Id));

    /// <summary>
    /// A2: the freeze policy is mutable only while the count is still Planned. Once Start has
    /// frozen the membership snapshot, the policy is immutable - enforced here in the DOMAIN so a
    /// non-HTTP caller cannot bypass it.
    /// </summary>
    public Result ChangeFreezePolicy(FreezePolicy freezePolicy, string? reason)
    {
        if (Status != InventoryCountStatus.Planned)
        {
            return Result.Failure(InventoryCountErrors.FreezePolicyNotMutable(Id, Status));
        }

        if (!Enum.IsDefined(freezePolicy))
        {
            return Result.Failure(InventoryCountErrors.InvalidFreezePolicy);
        }

        Result validation = ValidateFreezePolicy(freezePolicy, reason);
        if (validation.IsFailure)
        {
            return validation;
        }

        FreezePolicy = freezePolicy;
        FreezePolicyReason = NormalizeFreezePolicyReason(freezePolicy, reason);
        RowVersion++;
        return Result.Success();
    }

    public Result Abort(DateTime atUtc, string reason)
    {
        // A4 (RESOLUTION-011): aborting a Planned count would drop it without any countable
        // evidence; only an in-progress count with a live snapshot may be aborted.
        if (Status is not InventoryCountStatus.InProgress)
        {
            return Result.Failure(InventoryCountErrors.InvalidTransition(Id, Status, InventoryCountStatus.Aborted));
        }

        string? normalized = reason?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Result.Failure(InventoryCountErrors.AbortReasonRequired);
        }

        if (normalized.Length > 500)
        {
            return Result.Failure(InventoryCountErrors.ReasonTooLong);
        }

        DateTime earliestUtc = StartedAtUtc ?? PlannedAtUtc;
        if (atUtc < earliestUtc)
        {
            return Result.Failure(InventoryCountErrors.TimestampInvalid);
        }

        AbortReason = normalized;
        AbortedAtUtc = atUtc;
        Status = InventoryCountStatus.Aborted;
        RowVersion++;
        Raise(new InventoryCountAbortedDomainEvent(Id, WarehouseId));
        return Result.Success();
    }

    /// <summary>
    /// A10: writing an actual quantity (and therefore the difference) is allowed only while the
    /// count is InProgress; the persisted variance_reason may still be reviewed while Completed.
    /// The count-lines trigger applies the same rule at the database boundary.
    /// </summary>
    public Result RegisterActualMutation()
    {
        if (Status != InventoryCountStatus.InProgress)
        {
            return Result.Failure(InventoryCountErrors.InvalidTransition(
                Id, Status, InventoryCountStatus.InProgress));
        }

        RowVersion++;
        return Result.Success();
    }

    public Result RegisterLineMutation()
    {
        if (Status is not (InventoryCountStatus.InProgress or InventoryCountStatus.Completed))
        {
            return Result.Failure(InventoryCountErrors.InvalidTransition(
                Id, Status, InventoryCountStatus.InProgress));
        }

        RowVersion++;
        return Result.Success();
    }

    private static Result ValidateFreezePolicy(FreezePolicy freezePolicy, string? reason)
    {
        if (freezePolicy == FreezePolicy.SoftFreeze)
        {
            return string.IsNullOrWhiteSpace(reason)
                ? Result.Success()
                : Result.Failure(InventoryCountErrors.FreezePolicyReasonNotAllowed);
        }

        string? normalized = reason?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Result.Failure(InventoryCountErrors.FreezePolicyReasonRequired);
        }

        return normalized.Length > 500
            ? Result.Failure(InventoryCountErrors.ReasonTooLong)
            : Result.Success();
    }

    private static string? NormalizeFreezePolicyReason(FreezePolicy freezePolicy, string? reason) =>
        freezePolicy == FreezePolicy.SoftFreeze ? null : reason!.Trim();

    private Result Transition(
        InventoryCountStatus expected,
        InventoryCountStatus target,
        DateTime atUtc,
        DateTime? earliestUtc,
        Action applyTimestamp,
        IDomainEvent domainEvent)
    {
        if (Status != expected)
        {
            return Result.Failure(InventoryCountErrors.InvalidTransition(Id, Status, target));
        }

        if (earliestUtc is null || atUtc < earliestUtc.Value)
        {
            return Result.Failure(InventoryCountErrors.TimestampInvalid);
        }

        applyTimestamp();
        Status = target;
        RowVersion++;
        Raise(domainEvent);
        return Result.Success();
    }
}
