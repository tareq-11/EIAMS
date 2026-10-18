using Application.Abstractions.Data;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLineAssetSelections;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.DocumentLineAssetSelections;

/// <summary>
/// The single eligibility predicate a Transfer asset selection must satisfy (G-2): the asset must
/// currently sit in the source warehouse and its DERIVED status - read from the
/// <c>v_asset_current_status</c> view - must be InStock. Shared by the add-selection handler and the
/// submit validator so the rule cannot drift between draft editing and submission.
/// </summary>
internal static class TransferAssetSelectionRules
{
    public static async Task<Result> ValidateAsync(
        IApplicationDbContext context,
        WarehouseDocument document,
        Asset asset,
        CancellationToken cancellationToken)
    {
        if (asset.WarehouseId != document.WarehouseId)
        {
            return Result.Failure(
                DocumentLineAssetSelectionErrors.AssetNotInSourceWarehouse(asset.Id, document.WarehouseId));
        }

        AssetCurrentStatus? status = await context.AssetCurrentStatuses.AsNoTracking()
            .Where(item => item.AssetId == asset.Id)
            .Select(item => (AssetCurrentStatus?)item.CurrentStatus)
            .SingleOrDefaultAsync(cancellationToken);

        return status == AssetCurrentStatus.InStock
            ? Result.Success()
            : Result.Failure(DocumentLineAssetSelectionErrors.AssetNotInStock(asset.Id));
    }
}
