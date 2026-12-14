using SharedKernel;

namespace Domain.Assets;

/// <summary>
/// One individually numbered asset created by Receiving or Opening posting. Operational state is
/// derived from custody and movement history (D-AST-02); registration cancellation is persisted
/// separately so its status remains reliable even when history timestamps tie.
/// </summary>
public sealed class Asset : Entity
{
    private Asset() { }

    public Guid MaterialId { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public Guid? ReceiptLineId { get; private set; }
    public string AssetNumber { get; private set; }
    public string? SerialNumber { get; private set; }
    public DateOnly AcquisitionDate { get; private set; }
    public DateOnly? WarrantyExpiry { get; private set; }
    public int RowVersion { get; private set; }
    public bool IsCancelled { get; private set; }

    public void CancelRegistration()
    {
        if (IsCancelled)
        {
            return;
        }

        IsCancelled = true;
        RowVersion++;
    }

    public static Result<Asset> CreateReceived(
        Guid id,
        Guid materialId,
        Guid warehouseId,
        Guid receiptLineId,
        string assetNumber,
        DateOnly acquisitionDate,
        string? serialNumber = null,
        DateOnly? warrantyExpiry = null)
    {
        string normalizedAssetNumber = assetNumber.Trim();
        string? normalizedSerialNumber = string.IsNullOrWhiteSpace(serialNumber)
            ? null
            : serialNumber.Trim();

        if (string.IsNullOrWhiteSpace(normalizedAssetNumber) || normalizedAssetNumber.Length > 100)
        {
            return Result.Failure<Asset>(AssetErrors.AssetNumberInvalid);
        }

        if (normalizedSerialNumber?.Length > 200)
        {
            return Result.Failure<Asset>(AssetErrors.SerialNumberTooLong);
        }

        if (warrantyExpiry < acquisitionDate)
        {
            return Result.Failure<Asset>(AssetErrors.WarrantyBeforeAcquisition);
        }

        var asset = new Asset
        {
            Id = id,
            MaterialId = materialId,
            WarehouseId = warehouseId,
            ReceiptLineId = receiptLineId,
            AssetNumber = normalizedAssetNumber,
            SerialNumber = normalizedSerialNumber,
            AcquisitionDate = acquisitionDate,
            WarrantyExpiry = warrantyExpiry,
            RowVersion = 1
        };

        asset.Raise(new AssetCreatedDomainEvent(asset.Id, materialId, warehouseId, receiptLineId));

        return asset;
    }

    /// <summary>
    /// Moves the existing asset row to <paramref name="destinationWarehouseId"/> (G-2). The asset's
    /// identity is its <see cref="Entity.Id"/>, <see cref="AssetNumber"/> and <see cref="SerialNumber"/>;
    /// a Transfer relocates the same row and never creates a replacement, so none of those change,
    /// nor does <see cref="ReceiptLineId"/> (the provenance of the row that first received it).
    /// </summary>
    public Result MoveToWarehouse(Guid destinationWarehouseId)
    {
        if (destinationWarehouseId == Guid.Empty)
        {
            return Result.Failure(AssetErrors.WarehouseIdRequired);
        }

        if (WarehouseId == destinationWarehouseId)
        {
            return Result.Success();
        }

        WarehouseId = destinationWarehouseId;
        RowVersion++;

        return Result.Success();
    }
}
