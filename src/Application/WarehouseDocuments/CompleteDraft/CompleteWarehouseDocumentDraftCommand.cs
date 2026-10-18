using Application.Abstractions.Messaging;
using Application.WarehouseDocuments.GetById;
using Domain.Common;
using System.Text.Json.Serialization;

namespace Application.WarehouseDocuments.CompleteDraft;

public sealed record CompleteWarehouseDocumentDraftCommand(
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] DocumentType DocumentType,
    [property: JsonRequired] IReadOnlyList<CompleteWarehouseDocumentDraftLine> Lines,
    ReceivingDraftDetails? ReceivingInfo,
    IssueDraftDetails? IssueTo,
    TransferDraftDetails? TransferInfo,
    ReturnDraftDetails? ReturnInfo,
    AdjustmentDraftDetails? AdjustmentInfo,
    /// <summary>
    /// Cut-off date the opening inventory represents (D-OPEN-02, PRD §6.4).
    /// Required for <see cref="DocumentType.Opening"/>, forbidden for every
    /// other document type. It travels on create so the INSERT itself satisfies
    /// the database rule that an Opening row carries <c>opening_as_of_date</c>.
    /// </summary>
    DateOnly? OpeningAsOfDate,
    [property: JsonIgnore] Guid? IdempotencyKey = null) : ICommand<WarehouseDocumentDetailsResponse>;

public sealed record CompleteWarehouseDocumentDraftLine(
    [property: JsonRequired] Guid MaterialId,
    decimal? Quantity,
    decimal? Difference,
    Guid? UnitId,
    decimal? UnitPrice,
    string? BatchNumber,
    DateOnly? ExpiryDate,
    OpeningType? OpeningType,
    IReadOnlyList<Guid>? AssetIds = null,
    string? AdjustmentReason = null,
    IReadOnlyList<AssetInput>? AssetInputs = null);

/// <summary>
/// One unit's identity on an asset-creating line (Receiving or Opening). <see cref="AssetNumber"/>
/// is optional: absent or blank means the system generates one at post. <see cref="SerialNumber"/>
/// is required for a serial-tracked material and forbidden for a quantity-tracked one.
/// </summary>
public sealed record AssetInput(string? AssetNumber, string? SerialNumber);

public sealed record ReceivingDraftDetails(
    [property: JsonRequired] Guid SupplierPartyId,
    string? SupplierInvoiceRef);

public sealed record IssueDraftDetails(
    [property: JsonRequired] PartyType RecipientType,
    [property: JsonRequired] Guid RecipientId,
    [property: JsonRequired] string IssueReason);

public sealed record TransferDraftDetails(
    [property: JsonRequired] Guid DestinationWarehouseId,
    [property: JsonRequired] string TransferReason);

public sealed record ReturnDraftDetails(
    [property: JsonRequired] Guid OriginalIssueDocumentId,
    [property: JsonRequired] string ReturnReason);

public sealed record AdjustmentDraftDetails(
    [property: JsonRequired] AdjustmentKind AdjustmentKind,
    [property: JsonRequired] string Reason);
