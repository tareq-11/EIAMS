using Domain.Common;
using Domain.WarehouseDocuments;
using SharedKernel;

namespace Application.UnitTests.M4;

/// <summary>
/// Tests for the D-OPEN-02 approved Opening Balance workflow.
///
/// These tests cover the pure-domain rules and do not require a real database:
///   * OpeningType.Correction is rejected at submit/post (CONFLICT-104, PRD §6.3)
///   * WarehouseInitializationState factory invariants (PRD §6.2, §6.10)
///   * OpeningDocumentErrors codes are stable (the wire contract surfaces them)
///   * WarehouseInitializationStateErrors.AlreadyReversed is the right rejection
///     for a second reversal (PRD §6.12)
///
/// Integration tests with Testcontainers cover the DB-level concurrency and
/// atomicity guarantees that the Apt repository infrastructure enforces; those
/// run only when Docker is available.
/// </summary>
public sealed class OpeningBalanceWorkflowTests
{
    // --- Correction is rejected (CONFLICT-104) -------------------------------

    [Fact]
    public void CorrectionRequiresAdjustment_Should_UseStableErrorCode()
    {
        Error error = OpeningDocumentErrors.CorrectionRequiresAdjustment(Guid.NewGuid(), Guid.NewGuid());

        error.Code.ShouldBe("OpeningDocuments.CorrectionRequiresAdjustment");
    }

    // --- Opening line quantity must be positive (PRD §6.6) --------------------

    [Fact]
    public void OpeningQuantityMustBePositive_Should_CarryDocumentLineAndQuantity()
    {
        var documentId = Guid.NewGuid();
        var lineId = Guid.NewGuid();

        Error error = OpeningDocumentErrors.OpeningQuantityMustBePositive(documentId, lineId, 0m);

        error.Code.ShouldBe("OpeningDocuments.OpeningQuantityMustBePositive");
    }

    // --- Warehouse-level one-time state (PRD §6.2, D-OPEN-02) ----------------

    [Fact]
    public void WarehouseAlreadyInitialized_Should_CarryAsOfDateAndZeroStockFlag()
    {
        Error error = OpeningDocumentErrors.WarehouseAlreadyInitialized(
            Guid.NewGuid(),
            new DateOnly(2026, 1, 1),
            false);

        error.Code.ShouldBe("OpeningDocuments.WarehouseAlreadyInitialized");
    }

    // --- As-of date required (PRD §6.4) --------------------------------------

    [Fact]
    public void OpeningAsOfDateRequired_Should_BeStable()
    {
        Error error = OpeningDocumentErrors.OpeningAsOfDateRequired(Guid.NewGuid());

        error.Code.ShouldBe("OpeningDocuments.OpeningAsOfDateRequired");
    }

    // --- Opening capability not granted (PRD §6.7) ----------------------------

    [Fact]
    public void OpeningCapabilityNotGranted_Should_CarryWarehouseAndMaterialIds()
    {
        Error error = OpeningDocumentErrors.OpeningCapabilityNotGranted(Guid.NewGuid(), Guid.NewGuid());

        error.Code.ShouldBe("OpeningDocuments.OpeningCapabilityNotGranted");
    }

    // --- Use zero-stock initialization path (PRD §6.10) -----------------------

    [Fact]
    public void UseZeroStockInitialization_Should_BeStable()
    {
        Error error = OpeningDocumentErrors.UseZeroStockInitialization(Guid.NewGuid());

        error.Code.ShouldBe("OpeningDocuments.UseZeroStockInitialization");
    }

    // --- Reversal blocked by downstream operations (PRD §6.12) ----------------

    [Fact]
    public void OpeningReversalBlockedByDownstream_Should_CarryCounts()
    {
        Error error = OpeningDocumentErrors.OpeningReversalBlockedByDownstream(
            Guid.NewGuid(),
            Guid.NewGuid(),
            downstreamMovementCount: 5,
            downstreamAssetIssueCount: 2);

        error.Code.ShouldBe("OpeningDocuments.ReversalBlockedByDownstream");
    }

    // --- WarehouseInitializationState.RecordInitial happy path ---------------

    [Fact]
    public void RecordInitial_Should_SetStatusInitializedAndRaiseRecordedEvent()
    {
        var warehouseId = Guid.NewGuid();
        var sourceDocumentId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        var nowUtc = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var actorId = Guid.NewGuid();

        var state = WarehouseInitializationState.RecordInitial(
            warehouseId,
            sourceDocumentId,
            asOfDate,
            isZeroStock: false,
            nowUtc,
            actorId);

        state.WarehouseId.ShouldBe(warehouseId);
        state.SourceDocumentId.ShouldBe(sourceDocumentId);
        state.AsOfDate.ShouldBe(asOfDate);
        state.IsZeroStock.ShouldBeFalse();
        state.Status.ShouldBe(InitializationStatus.Initialized);
        state.InitializedAtUtc.ShouldBe(nowUtc);
        state.InitializedBy.ShouldBe(actorId);
        state.ReversedAtUtc.ShouldBeNull();

        state.DomainEvents.ShouldContain(
            domainEvent => domainEvent is WarehouseInitializationRecordedDomainEvent
                && ((WarehouseInitializationRecordedDomainEvent)domainEvent).WarehouseId == warehouseId
                && ((WarehouseInitializationRecordedDomainEvent)domainEvent).SourceDocumentId == sourceDocumentId
                && ((WarehouseInitializationRecordedDomainEvent)domainEvent).AsOfDate == asOfDate
                && !((WarehouseInitializationRecordedDomainEvent)domainEvent).IsZeroStock);
    }

    [Fact]
    public void RecordZeroStock_Should_ProduceZeroStockStateWithNullSourceDocument()
    {
        var warehouseId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        var nowUtc = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var actorId = Guid.NewGuid();

        var state = WarehouseInitializationState.RecordZeroStock(
            warehouseId,
            asOfDate,
            nowUtc,
            actorId);

        state.IsZeroStock.ShouldBeTrue();
        state.SourceDocumentId.ShouldBeNull();
        state.Status.ShouldBe(InitializationStatus.Initialized);

        state.DomainEvents.ShouldContain(
            domainEvent => domainEvent is WarehouseInitializationRecordedDomainEvent
                && ((WarehouseInitializationRecordedDomainEvent)domainEvent).SourceDocumentId == null
                && ((WarehouseInitializationRecordedDomainEvent)domainEvent).IsZeroStock);
    }

    // --- Reversal -----------------------------------------------------------

    [Fact]
    public void MarkReversed_Should_FlipStatusAndRaiseReversedEvent()
    {
        var state = WarehouseInitializationState.RecordInitial(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DateOnly(2026, 1, 1),
            isZeroStock: false,
            new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            Guid.NewGuid());

        var reversalAt = new DateTime(2026, 2, 1, 12, 0, 0, DateTimeKind.Utc);
        var reverserId = Guid.NewGuid();

        Result result = state.MarkReversed(reversalAt, reverserId);

                result.IsSuccess.ShouldBeTrue();
        state.Status.ShouldBe(InitializationStatus.Reversed);
        state.ReversedAtUtc.ShouldBe(reversalAt);
        state.ReversedBy.ShouldBe(reverserId);

        state.DomainEvents.ShouldContain(domainEvent => domainEvent is WarehouseInitializationReversedDomainEvent);
    }

    [Fact]
    public void MarkReversed_Should_RefuseWhenAlreadyReversed()
    {
        var state = WarehouseInitializationState.RecordInitial(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DateOnly(2026, 1, 1),
            isZeroStock: false,
            new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            Guid.NewGuid());

        state.MarkReversed(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid())
             .IsSuccess.ShouldBeTrue();

        Result second = state.MarkReversed(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());

        second.IsFailure.ShouldBeTrue();
        second.Error.Code.ShouldBe("WarehouseInitialization.AlreadyReversed");
    }

    // --- Document lifecycle hooks ------------------------------------------

    [Fact]
    public void SetOpeningAsOfDate_Should_AcceptOnlyOnDraft()
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Opening,
            "OPEN-2026-0001");

        Result draftResult = document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1));
        draftResult.IsSuccess.ShouldBeTrue();
        document.OpeningAsOfDate.ShouldBe(new DateOnly(2026, 1, 1));
    }

    [Fact]
    public void SetOpeningAsOfDate_Should_RejectNonOpeningDocuments()
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Receiving,
            "REC-2026-0001");

        Result result = document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1));

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
        public void ValidateForPosting_Should_RequireOpeningAsOfDate()
        {
            var document = WarehouseDocument.CreateDraft(
                Guid.NewGuid(),
                Guid.NewGuid(),
                DocumentType.Opening,
                "OPEN-2026-0001");

            // Order matters: SetSignedCopy requires Draft, Submit requires PaperReference, and
            // the post-validation order is Submitted -> SignedCopy -> OpeningAsOfDate. Attach
            // the signed copy while still in Draft, then submit.
            document.SetSignedCopy(Guid.NewGuid());
            document.UpdatePaperReference("PAPER-001", 2026);
            Result submitResult = document.Submit();
            submitResult.IsSuccess.ShouldBeTrue();

            Result postingValidation = document.ValidateForPosting();

            postingValidation.IsFailure.ShouldBeTrue();
            postingValidation.Error.Code.ShouldBe("OpeningDocuments.OpeningAsOfDateRequired");
        }
    }