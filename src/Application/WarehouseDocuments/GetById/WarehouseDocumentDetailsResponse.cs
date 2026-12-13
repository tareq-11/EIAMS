namespace Application.WarehouseDocuments.GetById;

public sealed class WarehouseDocumentDetailsResponse
{
    public Guid Id { get; init; }
    public Guid WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
    public Guid? CreatedBy { get; init; }
    public string DocumentType { get; init; }
    public string? PaperDocumentNumber { get; init; }
    public int? PaperDocumentYear { get; init; }
    public string SystemReferenceNumber { get; init; }
    public Guid? SignedCopyAttachmentId { get; init; }
    public string DocumentStatus { get; init; }
    public Guid? PostedBy { get; init; }
    public DateTime? PostedAtUtc { get; init; }
    public Guid? ReversalOfDocumentId { get; init; }
    public Guid? ReversedByDocumentId { get; set; }
    public int RowVersion { get; init; }
    public DateOnly? OpeningAsOfDate { get; init; }
    public bool OpeningIsZeroStock { get; init; }
    public ReceivingInfoResponse? ReceivingInfo { get; set; }
    public IssueToResponse? IssueTo { get; set; }
    public TransferInfoResponse? TransferInfo { get; set; }
    public ReturnInfoResponse? ReturnInfo { get; set; }
    public InventoryAdjustmentResponse? InventoryAdjustment { get; set; }
    public List<DocumentLineResponse> Lines { get; set; } = [];
    public List<DocumentAttachmentResponse> Attachments { get; set; } = [];
}

public sealed class DocumentLineResponse
{
    public Guid Id { get; init; }
    public Guid? SourceLineId { get; init; }
    public Guid MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialNameAr { get; init; } = string.Empty;
    public string? UnitSymbol { get; init; }
    public string LineType { get; init; }
    public decimal Quantity { get; init; }
    public Guid? UnitId { get; init; }
    public decimal BaseQuantity { get; init; }
    public decimal? UnitPrice { get; init; }
    public string? BatchNumber { get; init; }
    public DateOnly? ExpiryDate { get; init; }
    public string? OpeningType { get; init; }
    public List<DocumentLineAssetResponse> Assets { get; set; } = [];
    public List<DocumentLineSelectedAssetResponse> SelectedAssets { get; set; } = [];
    public AdjustmentLineResponse? Adjustment { get; set; }
}

public sealed class ReceivingInfoResponse
{
    public string SupplierRef { get; init; }
    public string? SupplierInvoiceRef { get; init; }
    public string ReceivingType { get; init; }
}

public sealed class IssueToResponse
{
    public string RecipientType { get; init; }
    public Guid RecipientId { get; init; }
    public string IssueReason { get; init; }
    public string? RecipientDisplayName { get; set; }
    public string? RecipientStatus { get; set; }
}

public sealed class TransferInfoResponse
{
    public Guid DestinationWarehouseId { get; init; }
    public string TransferReason { get; init; }
}

public sealed class ReturnInfoResponse
{
    public Guid OriginalIssueDocumentId { get; init; }
    public string ReturnReason { get; init; }
    public string? OriginalRecipientType { get; set; }
    public Guid? OriginalRecipientId { get; set; }
    public string? OriginalRecipientDisplayName { get; set; }
    public string? OriginalRecipientStatus { get; set; }
}

public sealed class InventoryAdjustmentResponse
{
    public Guid? CountId { get; init; }
    public string AdjustmentKind { get; init; }
    public string Status { get; init; }
    public string Reason { get; init; }
}

public sealed class AdjustmentLineResponse
{
    public decimal Difference { get; init; }
    public string Reason { get; init; }
}

public sealed class DocumentLineSelectedAssetResponse
{
    public Guid SelectionId { get; init; }
    public Guid AssetId { get; init; }
    public string AssetNumber { get; init; }
    public string? SerialNumber { get; init; }
}

public sealed class DocumentLineAssetResponse
{
    public Guid Id { get; init; }
    public Guid? WarehouseId { get; set; }
    public string AssetNumber { get; init; }
    public string? SerialNumber { get; init; }
    public DateOnly AcquisitionDate { get; init; }
    public DateOnly? WarrantyExpiry { get; init; }
}

public sealed class DocumentAttachmentResponse
{
    public Guid Id { get; init; }
    public string AttachmentType { get; init; }
    public string OriginalFilename { get; init; }
    public string MimeType { get; init; }
    public long FileSize { get; init; }
    public DateTime UploadedAtUtc { get; init; }
}
