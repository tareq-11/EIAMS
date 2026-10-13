using Application.Abstractions.Assets;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Infrastructure.Assets;

internal sealed class ReceivedAssetFactory(
    IAssetNumberGenerator assetNumberGenerator,
    IOptions<AssetCreationOptions> options) : IReceivedAssetFactory
{
    public Result<IReadOnlyList<Asset>> CreateForLine(
        DocumentLine line,
        Guid warehouseId,
        DateTime postedAtUtc,
        IReadOnlyList<CapturedAssetIdentity>? capturedIdentities = null)
    {
        if (line.LineType != DocumentLineType.Asset)
        {
            return Array.Empty<Asset>();
        }

        if (decimal.Truncate(line.BaseQuantity) != line.BaseQuantity)
        {
            return Result.Failure<IReadOnlyList<Asset>>(
                DocumentLineErrors.AssetQuantityMustBeWhole(line.Id, line.BaseQuantity));
        }

        if (line.BaseQuantity > options.Value.MaxAssetsPerLine)
        {
            return Result.Failure<IReadOnlyList<Asset>>(
                DocumentLineErrors.AssetQuantityLimitExceeded(
                    line.Id,
                    line.BaseQuantity,
                    options.Value.MaxAssetsPerLine));
        }

        int count = decimal.ToInt32(line.BaseQuantity);
        var acquisitionDate = DateOnly.FromDateTime(postedAtUtc);

        if (capturedIdentities is null || capturedIdentities.Count == 0)
        {
            // The line captured no per-unit identity (it was authored one line at a time), so every
            // unit is numbered by the generator. Kept deliberately: the single-line write path is
            // still a supported way to build a Receiving or Opening document.
            return CreateGenerated(line, warehouseId, acquisitionDate, count);
        }

        if (capturedIdentities.Count != count)
        {
            return Result.Failure<IReadOnlyList<Asset>>(
                DocumentLineErrors.AssetInputCountMismatch(line.Id, count, capturedIdentities.Count));
        }

        CapturedAssetIdentity[] ordered = capturedIdentities.OrderBy(input => input.UnitIndex).ToArray();

        // Fail closed rather than silently dropping or double-creating a unit.
        for (int index = 0; index < count; index++)
        {
            if (ordered[index].UnitIndex != index || ordered[index].DocumentLineId != line.Id)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineErrors.AssetInputIndexMismatch(line.Id, count));
            }
        }

        var assets = new List<Asset>(count);

        foreach (CapturedAssetIdentity captured in ordered)
        {
            var assetId = Guid.NewGuid();
            string assetNumber = captured.AssetNumber ?? assetNumberGenerator.Generate(assetId);

            Result<Asset> assetResult = Asset.CreateReceived(
                assetId,
                line.MaterialId,
                warehouseId,
                line.Id,
                assetNumber,
                acquisitionDate,
                captured.SerialNumber);

            if (assetResult.IsFailure)
            {
                return Result.Failure<IReadOnlyList<Asset>>(assetResult.Error);
            }

            assets.Add(assetResult.Value);
        }

        return assets;
    }

    private Result<IReadOnlyList<Asset>> CreateGenerated(
        DocumentLine line,
        Guid warehouseId,
        DateOnly acquisitionDate,
        int count)
    {
        var assets = new List<Asset>(count);

        for (int index = 0; index < count; index++)
        {
            var assetId = Guid.NewGuid();
            Result<Asset> assetResult = Asset.CreateReceived(
                assetId,
                line.MaterialId,
                warehouseId,
                line.Id,
                assetNumberGenerator.Generate(assetId),
                acquisitionDate);

            if (assetResult.IsFailure)
            {
                return Result.Failure<IReadOnlyList<Asset>>(assetResult.Error);
            }

            assets.Add(assetResult.Value);
        }

        return assets;
    }
}