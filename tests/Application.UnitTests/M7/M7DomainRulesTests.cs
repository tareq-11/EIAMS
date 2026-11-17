using Domain.Common;
using Domain.Custodies;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using SharedKernel;

namespace Application.UnitTests.M7;

public sealed class M7DomainRulesTests
{
    [Fact]
    public void InventoryCount_Should_CompleteLifecycle_AndIncrementVersion()
    {
        // Arrange
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.HardFreeze, plannedAt, "Stock is quarantined").Value;

        // Act
        Result start = count.Start(plannedAt.AddMinutes(1));
        Result complete = count.Complete(plannedAt.AddMinutes(2), true);
        Result close = count.Close(plannedAt.AddMinutes(3), true);

        // Assert
        start.IsSuccess.ShouldBeTrue();
        complete.IsSuccess.ShouldBeTrue();
        close.IsSuccess.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Closed);
        count.RowVersion.ShouldBe(4);
    }

    [Fact]
    public void InventoryCount_Should_RejectInvalidScopeReference()
    {
        // Arrange

        // Act
        Result<InventoryCount> result = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Cycle, InventoryCountScopeType.MaterialDomain,
            null, FreezePolicy.SoftFreeze, DateTime.UtcNow);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryCountErrors.ScopeReferenceInvalid);
    }

    [Fact]
    public void InventoryCount_Should_RejectSkippedTransition()
    {
        // Arrange
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Surprise, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.SoftFreeze, DateTime.UtcNow).Value;

        // Act
        Result result = count.Complete(DateTime.UtcNow.AddMinutes(1), true);

        // Assert
        result.IsFailure.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Planned);
    }

    [Fact]
    public void InventoryCount_Should_AbortInProgressOnly_WithPersistedReason()
    {
        // A4 (RESOLUTION-011): abort requires a non-blank reason, is possible only from
        // InProgress (Planned -> Aborted is rejected) and the reason stays on the count.
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Surprise, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.HardFreeze, plannedAt, "Stock is quarantined").Value;

        Result plannedAbort = count.Abort(plannedAt.AddMinutes(2), "Wrong reason");
        plannedAbort.IsFailure.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Planned);

        count.Start(plannedAt.AddMinutes(1)).IsSuccess.ShouldBeTrue();
        count.Abort(plannedAt.AddMinutes(2), " ").IsFailure.ShouldBeTrue();
        count.Abort(plannedAt.AddMinutes(2), new string('\u0645', 501)).IsFailure.ShouldBeTrue();
        Result result = count.Abort(plannedAt.AddMinutes(2), "Sheets were recounted twice");

        result.IsSuccess.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Aborted);
        count.AbortedAtUtc.ShouldBe(plannedAt.AddMinutes(2));
        count.AbortReason.ShouldBe("Sheets were recounted twice");
        count.RowVersion.ShouldBe(3);
        count.Start(plannedAt.AddMinutes(3)).IsFailure.ShouldBeTrue();
        count.Close(plannedAt.AddMinutes(3), true).IsFailure.ShouldBeTrue();
        count.Abort(plannedAt.AddMinutes(3), "again").IsFailure.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Aborted);
    }

    [Theory]
    [InlineData(FreezePolicy.SoftFreeze, null)]
    [InlineData(FreezePolicy.HardFreeze, "Dock area is sealed")]
    public void InventoryCount_Should_ChangeFreezePolicyWhilePlanned(FreezePolicy freezePolicy, string? reason)
    {
        // A2: the policy stays mutable only while Planned, with the same reason contract as Plan.
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.SoftFreeze, plannedAt).Value;

        Result change = count.ChangeFreezePolicy(freezePolicy, reason);

        change.IsSuccess.ShouldBeTrue();
        count.FreezePolicy.ShouldBe(freezePolicy);
        count.FreezePolicyReason.ShouldBe(reason);
        count.RowVersion.ShouldBe(2);
    }

    [Fact]
    public void InventoryCount_Should_RejectFreezePolicyChange_AfterStart()
    {
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.SoftFreeze, plannedAt).Value;
        count.Start(plannedAt.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        Result result = count.ChangeFreezePolicy(FreezePolicy.HardFreeze, "Too late");

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryCounts.FreezePolicyNotMutable");
        count.FreezePolicy.ShouldBe(FreezePolicy.SoftFreeze);
        count.FreezePolicyReason.ShouldBeNull();
        count.RowVersion.ShouldBe(2);
    }

    [Fact]
    public void InventoryCount_Should_RequireVarianceReasons_BeforeCompletingOrClosing()
    {
        // The variance-reason precondition lives in the DOMAIN: the caller hands over the state
        // it read from the database and the domain refuses the transition when it is not met.
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.SoftFreeze, plannedAt).Value;
        count.Start(plannedAt.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        Result refusedComplete = count.Complete(plannedAt.AddMinutes(2), false);

        refusedComplete.IsFailure.ShouldBeTrue();
        refusedComplete.Error.Code.ShouldBe("InventoryCounts.VarianceReasonsRequired");
        count.Status.ShouldBe(InventoryCountStatus.InProgress);
        count.CompletedAtUtc.ShouldBeNull();

        // The message names both gated transitions.
        refusedComplete.Error.Description.ShouldContain("completed");
        refusedComplete.Error.Description.ShouldContain("closed");

        count.Complete(plannedAt.AddMinutes(2), true).IsSuccess.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Completed);

        Result refusedClose = count.Close(plannedAt.AddMinutes(3), false);

        refusedClose.IsFailure.ShouldBeTrue();
        refusedClose.Error.Code.ShouldBe("InventoryCounts.VarianceReasonsRequired");
        count.Status.ShouldBe(InventoryCountStatus.Completed);

        count.Close(plannedAt.AddMinutes(3), true).IsSuccess.ShouldBeTrue();
        count.Status.ShouldBe(InventoryCountStatus.Closed);
    }

    [Fact]
    public void InventoryCount_Should_ReportTheTransitionError_BeforeTheVarianceGate()
    {
        // A count that cannot be completed reports the TRANSITION error, even when the
        // variance precondition is not met.
        DateTime plannedAt = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
            null, FreezePolicy.SoftFreeze, plannedAt).Value;

        Result result = count.Complete(plannedAt.AddMinutes(1), false);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryCounts.InvalidTransition");
        count.Status.ShouldBe(InventoryCountStatus.Planned);
    }

    [Fact]
    public void InventoryCountLine_Should_ComputeSignedDifference()
    {
        // Arrange
        InventoryCountLine line = InventoryCountLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 10m).Value;

        // Act
        Result result = line.RecordActual(7.5m);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        line.ActualQuantity.ShouldBe(7.5m);
        line.Difference.ShouldBe(-2.5m);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void InventoryCountLine_Should_RejectInvalidAssetActual(decimal actual)
    {
        // Arrange
        InventoryCountLine line = InventoryCountLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1m).Value;

        // Act
        Result result = line.RecordActual(actual);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void InventoryCountLine_Should_RequireReasonForVariance()
    {
        // Arrange
        InventoryCountLine line = InventoryCountLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 4m).Value;
        line.RecordActual(3m);

        // Act
        bool before = line.HasRequiredVarianceReason();
        Result update = line.SetVarianceReason("  damaged during storage  ");

        // Assert
        before.ShouldBeFalse();
        update.IsSuccess.ShouldBeTrue();
        line.HasRequiredVarianceReason().ShouldBeTrue();
        line.VarianceReason.ShouldBe("damaged during storage");
    }

    [Fact]
    public void QuantityAdjustment_Should_PostAndReverse()
    {
        // Arrange
        InventoryAdjustment adjustment = InventoryAdjustment.Create(
            Guid.NewGuid(), null, AdjustmentKind.DirectCorrection, "Physical count variance").Value;

        // Act
        Result post = adjustment.MarkPosted();
        Result reverse = adjustment.MarkReversed();

        // Assert
        post.IsSuccess.ShouldBeTrue();
        reverse.IsSuccess.ShouldBeTrue();
        adjustment.Status.ShouldBe(InventoryAdjustmentStatus.Reversed);
    }

    [Fact]
    public void DisposalAdjustment_Should_RejectReversal()
    {
        // Arrange
        InventoryAdjustment adjustment = InventoryAdjustment.Create(
            Guid.NewGuid(), null, AdjustmentKind.Disposal, "Unserviceable asset").Value;
        adjustment.MarkPosted();

        // Act
        Result result = adjustment.MarkReversed();

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Disposals.ReversalNotAllowed");
    }

    [Fact]
    public void CountVarianceAdjustment_WithoutCountReference_Should_BeRejected()
    {
        // Act
        Result<InventoryAdjustment> result = InventoryAdjustment.Create(
            Guid.NewGuid(), null, AdjustmentKind.CountVariance, "Physical count variance");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryAdjustmentErrors.CountIdRequired);
    }

    [Fact]
    public void CountVarianceAdjustment_WithCountReference_Should_CreateCountLinkedDraft()
    {
        // Arrange
        var countId = Guid.NewGuid();

        // Act
        Result<InventoryAdjustment> result = InventoryAdjustment.Create(
            Guid.NewGuid(), countId, AdjustmentKind.CountVariance, "Physical count variance");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.CountId.ShouldBe(countId);
        result.Value.Status.ShouldBe(InventoryAdjustmentStatus.Draft);
    }

    [Fact]
    public void DirectCorrectionAdjustment_WithCountReference_Should_BeRejected()
    {
        // Act
        Result<InventoryAdjustment> result = InventoryAdjustment.Create(
            Guid.NewGuid(), Guid.NewGuid(), AdjustmentKind.DirectCorrection, "Manual correction");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryAdjustmentErrors.CountIdForbidden);
    }

    [Fact]
    public void AdjustmentLine_Should_RequireSignedNonZeroDifference_ForQuantityAdjustment()
    {
        // Arrange

        // Act
        Result<AdjustmentLine> result = AdjustmentLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), 0m, "No variance");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(AdjustmentLineErrors.ZeroDifference);
    }

    [Fact]
    public void Custody_Should_CloseForDisposal_WithoutReturnReference()
    {
        // Arrange
        DateTime fromUtc = DateTime.UtcNow.AddMinutes(-2);
        Custody custody = Custody.Open(Guid.NewGuid(), Guid.NewGuid(), PartyType.Employee,
            Guid.NewGuid(), CustodyKind.Personal, Guid.NewGuid(), fromUtc).Value;
        var disposalDocumentId = Guid.NewGuid();

        // Act
        Result result = custody.CloseForDisposal(disposalDocumentId, fromUtc.AddMinutes(1));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        custody.Status.ShouldBe(CustodyStatus.Closed);
        custody.ReturnDocumentId.ShouldBeNull();
        custody.DisposalDocumentId.ShouldBe(disposalDocumentId);
    }
}
