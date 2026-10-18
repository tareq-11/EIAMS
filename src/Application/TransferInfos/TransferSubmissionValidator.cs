using Application.Abstractions.Data;
using Application.Abstractions.Policies;
using Application.Abstractions.Posting;
using Application.DocumentLineAssetSelections;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.TransferInfos;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.TransferInfos;

internal sealed class TransferSubmissionValidator(
    IApplicationDbContext context,
    ITransferPolicyService transferPolicyService) : IDocumentSubmissionValidator
{
    public DocumentType DocumentType => DocumentType.Transfer;

    public async Task<Result> ValidateAsync(
        WarehouseDocument document,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        if (document.ReversalOfDocumentId is not null)
        {
            return Result.Success();
        }

        TransferInfo? transferInfo = await context.TransferInfos
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == document.Id, cancellationToken);

        if (transferInfo is null)
        {
            return Result.Failure(TransferInfoErrors.Required(document.Id));
        }

        Result destinationResult = await ValidateDestinationAsync(context, document, transferInfo, cancellationToken);

        if (destinationResult.IsFailure)
        {
            return destinationResult;
        }

        Result policyResult = await transferPolicyService.EnsureTransferAllowedAsync(
            document.WarehouseId,
            transferInfo.DestinationWarehouseId,
            cancellationToken);

        if (policyResult.IsFailure)
        {
            return policyResult;
        }

        // G-2: an Asset line transfers EXISTING assets. There must be exactly one selected asset per
        // unit, each currently InStock in the source warehouse, validated through the same rule the
        // add-selection handler uses so draft editing and submission cannot drift.
        var assetLines = lines
            .Where(line => line.LineType == DocumentLineType.Asset)
            .ToList();
        if (assetLines.Count == 0)
        {
            return Result.Success();
        }

        List<DocumentLineAssetSelection> selections = await context.DocumentLineAssetSelections
            .AsNoTracking()
            .Where(selection => selection.DocumentId == document.Id)
            .ToListAsync(cancellationToken);

        Guid[] assetIds = selections.Select(selection => selection.AssetId).Distinct().ToArray();
        Dictionary<Guid, Asset> assetsById = assetIds.Length == 0
            ? []
            : await context.Assets
                .AsNoTracking()
                .Where(asset => assetIds.Contains(asset.Id))
                .ToDictionaryAsync(asset => asset.Id, cancellationToken);

        foreach (DocumentLine assetLine in assetLines)
        {
            var lineSelections = selections
                .Where(selection => selection.DocumentLineId == assetLine.Id)
                .ToList();

            if (decimal.Truncate(assetLine.BaseQuantity) != assetLine.BaseQuantity ||
                lineSelections.Count != decimal.ToInt32(assetLine.BaseQuantity))
            {
                return Result.Failure(DocumentLineAssetSelectionErrors.CountMismatch(
                    assetLine.Id,
                    assetLine.BaseQuantity,
                    lineSelections.Count));
            }

            foreach (DocumentLineAssetSelection selection in lineSelections)
            {
                if (!assetsById.TryGetValue(selection.AssetId, out Asset? asset))
                {
                    return Result.Failure(AssetErrors.NotFound(selection.AssetId));
                }

                Result eligibility = await TransferAssetSelectionRules.ValidateAsync(
                    context,
                    document,
                    asset,
                    cancellationToken);

                if (eligibility.IsFailure)
                {
                    return eligibility;
                }
            }
        }

        return Result.Success();
    }

    internal static async Task<Result> ValidateDestinationAsync(
        IApplicationDbContext context,
        WarehouseDocument document,
        TransferInfo transferInfo,
        CancellationToken cancellationToken)
    {
        if (transferInfo.DestinationWarehouseId == document.WarehouseId)
        {
            return Result.Failure(TransferInfoErrors.DestinationSameAsSource(document.Id, document.WarehouseId));
        }

        Warehouse? destination = await context.Warehouses
            .AsNoTracking()
            .SingleOrDefaultAsync(warehouse => warehouse.Id == transferInfo.DestinationWarehouseId, cancellationToken);

        if (destination is null)
        {
            return Result.Failure(WarehouseErrors.NotFound(transferInfo.DestinationWarehouseId));
        }

        if (destination.Status != Status.Active)
        {
            return Result.Failure(WarehouseErrors.Inactive(destination.Id));
        }

        return destination.CanHoldStock
            ? Result.Success()
            : Result.Failure(WarehouseErrors.CannotHoldStock(destination.Id));
    }
}
