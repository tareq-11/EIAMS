using Application.WarehouseDocuments.CompleteDraft;
using Domain.Common;
using Domain.WarehouseDocuments;
using FluentValidation.TestHelper;

namespace Application.UnitTests.M4;

/// <summary>
/// D-OPEN-02 (PRD §6.4): the opening as-of date travels on the complete-draft
/// create command. It is required for <see cref="DocumentType.Opening"/> and
/// forbidden for every other document type.
/// </summary>
public sealed class CompleteWarehouseDocumentDraftOpeningAsOfDateTests
{
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly Guid MaterialId = Guid.NewGuid();
    private static readonly Guid UnitId = Guid.NewGuid();
    private static readonly DateOnly AsOfDate = new(2026, 1, 15);

    private readonly CompleteWarehouseDocumentDraftCommandValidator validator = new();

    [Fact]
    public void Validator_Should_AcceptOpeningWithAsOfDate()
    {
        CompleteWarehouseDocumentDraftCommand command = MinimumFor(DocumentType.Opening) with { OpeningAsOfDate = AsOfDate };

        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(command);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validator_Should_RejectOpeningWithoutAsOfDate_WithStableDomainCodeAndArabicCopy()
    {
        CompleteWarehouseDocumentDraftCommand command = MinimumFor(DocumentType.Opening);

        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.OpeningAsOfDate)
            .WithErrorCode(CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateRequired.Code);
        result.Errors
            .Single(error => error.PropertyName == nameof(CompleteWarehouseDocumentDraftCommand.OpeningAsOfDate))
            .ErrorMessage.ShouldBe(CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateRequired.Description);
        // Code parity with the domain gate that re-enforces the same rule at
        // submit/post, so one machine code cannot come to mean two decisions.
        CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateRequired.Code
            .ShouldBe(OpeningDocumentErrors.OpeningAsOfDateRequired(Guid.Empty).Code);
    }

    [Theory]
    [InlineData(DocumentType.Receiving)]
    [InlineData(DocumentType.Issue)]
    [InlineData(DocumentType.Transfer)]
    [InlineData(DocumentType.Return)]
    [InlineData(DocumentType.Adjustment)]
    public void Validator_Should_RejectAsOfDateOnNonOpeningTypes_WithDetailsMismatchCode(
        DocumentType documentType)
    {
        CompleteWarehouseDocumentDraftCommand command = MinimumFor(documentType) with { OpeningAsOfDate = AsOfDate };

        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.OpeningAsOfDate)
            .WithErrorCode(CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateNotAllowed.Code);
    }

    [Theory]
    [InlineData(DocumentType.Receiving)]
    [InlineData(DocumentType.Issue)]
    [InlineData(DocumentType.Transfer)]
    [InlineData(DocumentType.Return)]
    [InlineData(DocumentType.Adjustment)]
    public void Validator_Should_LeaveAbsentAsOfDateAloneForNonOpeningTypes(
        DocumentType documentType)
    {
        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(MinimumFor(documentType));

        result.ShouldNotHaveValidationErrorFor(item => item.OpeningAsOfDate);
        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void RejectingCodes_Should_StayInParityWithTheDomainCodes()
    {
        CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateRequired.Code
            .ShouldBe(OpeningDocumentErrors.OpeningAsOfDateRequired(Guid.Empty).Code);
        CompleteWarehouseDocumentDraftErrors.OpeningAsOfDateNotAllowed.Code
            .ShouldBe(WarehouseDocumentErrors.CompleteDraftDetailsMismatch(DocumentType.Opening).Code);
    }

    /// <summary>
    /// A minimal command that passes every other complete-draft rule, so the
    /// assertions only ever read the opening as-of date rule.
    /// </summary>
    private static CompleteWarehouseDocumentDraftCommand MinimumFor(DocumentType documentType)
    {
        bool isAdjustment = documentType == DocumentType.Adjustment;
        bool carriesOpeningType = documentType is DocumentType.Opening or DocumentType.Receiving;
        var line = new CompleteWarehouseDocumentDraftLine(
            MaterialId: MaterialId,
            Quantity: isAdjustment ? null : 1m,
            Difference: isAdjustment ? 1m : null,
            UnitId: UnitId,
            UnitPrice: null,
            BatchNumber: null,
            ExpiryDate: null,
            OpeningType: carriesOpeningType ? OpeningType.Initial : null,
            AdjustmentReason: null);

        return new CompleteWarehouseDocumentDraftCommand(
            WarehouseId,
            documentType,
            [line],
            ReceivingInfo: null,
            IssueTo: null,
            TransferInfo: null,
            ReturnInfo: null,
            AdjustmentInfo: isAdjustment
                ? new AdjustmentDraftDetails(AdjustmentKind.DirectCorrection, "Count correction")
                : null,
            OpeningAsOfDate: null);
    }
}
