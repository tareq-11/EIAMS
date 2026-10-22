using Application.WarehouseDocuments.CompleteDraft;
using Domain.Common;
using FluentValidation.TestHelper;

namespace Application.UnitTests.M4;

/// <summary>
/// The complete-draft validator accepts <c>AssetIds</c> on a Transfer line (it is a shape validator)
/// and keeps rejecting them on Receiving and Opening (which capture new identities instead). R11
/// (decision D-RAE-01) defers individual asset transfer to v2: the asset selection itself is refused
/// by the add-selection handler, not here.
/// </summary>
public sealed class CompleteWarehouseDocumentDraftAssetSelectionTests
{
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly Guid MaterialId = Guid.NewGuid();
    private static readonly Guid UnitId = Guid.NewGuid();
    private static readonly Guid AssetId = Guid.NewGuid();

    private readonly CompleteWarehouseDocumentDraftCommandValidator validator = new();

    [Fact]
    public void Validator_Should_AcceptAssetIds_OnTransferLine()
    {
        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(CreateCommand(DocumentType.Transfer, includeAssetIds: true));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validator_Should_AcceptAssetIds_OnIssueAndReturnLines()
    {
        validator.TestValidate(CreateCommand(DocumentType.Issue, includeAssetIds: true))
            .ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(CreateCommand(DocumentType.Return, includeAssetIds: true))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(DocumentType.Receiving)]
    [InlineData(DocumentType.Opening)]
    public void Validator_Should_RejectAssetIds_OnReceivingAndOpeningLines(DocumentType documentType)
    {
        TestValidationResult<CompleteWarehouseDocumentDraftCommand> result =
            validator.TestValidate(CreateCommand(documentType, includeAssetIds: true));

        result.ShouldHaveValidationErrorFor("Lines[0].AssetIds");
    }

    private static CompleteWarehouseDocumentDraftCommand CreateCommand(DocumentType documentType, bool includeAssetIds)
    {
        var line = new CompleteWarehouseDocumentDraftLine(
            MaterialId: MaterialId,
            Quantity: 1m,
            Difference: null,
            UnitId: UnitId,
            UnitPrice: null,
            BatchNumber: null,
            ExpiryDate: null,
            OpeningType: documentType is DocumentType.Receiving or DocumentType.Opening ? OpeningType.Initial : null,
            AssetIds: includeAssetIds ? [AssetId] : null);

        return new CompleteWarehouseDocumentDraftCommand(
            WarehouseId,
            documentType,
            [line],
            ReceivingInfo: documentType == DocumentType.Receiving
                ? new ReceivingDraftDetails(Guid.NewGuid(), null)
                : null,
            IssueTo: documentType == DocumentType.Issue
                ? new IssueDraftDetails(PartyType.Employee, Guid.NewGuid(), "Reason")
                : null,
            TransferInfo: documentType == DocumentType.Transfer
                ? new TransferDraftDetails(Guid.NewGuid(), "Replenishment")
                : null,
            ReturnInfo: documentType == DocumentType.Return
                ? new ReturnDraftDetails(Guid.NewGuid(), "Reason")
                : null,
            AdjustmentInfo: null,
            OpeningAsOfDate: documentType == DocumentType.Opening ? new DateOnly(2026, 1, 1) : null);
    }
}
