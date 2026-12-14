using Application.Abstractions.Assets;
using Application.Abstractions.Data;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.ReturnInfos;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.Assets;

internal sealed class AssetPostingSelectionService(
    IApplicationDbContext context,
    IAssetKeyLock assetKeyLock)
{
    private readonly Dictionary<Guid, IReadOnlyList<Asset>> issueSelectionsByDocumentId = [];
    private readonly Dictionary<Guid, IReadOnlyList<AssetCustodySelection>> returnSelectionsByDocumentId = [];
    private readonly Dictionary<Guid, IReadOnlyList<Asset>> transferSelectionsByDocumentId = [];

    public async Task<Result<IReadOnlyList<Asset>>> LockAndValidateForIssueAsync(
        WarehouseDocument document,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<DocumentLineAssetSelection>> selectionsResult =
            await LoadAndValidateCountsAsync(document.Id, lines, cancellationToken);

        if (selectionsResult.IsFailure)
        {
            return Result.Failure<IReadOnlyList<Asset>>(selectionsResult.Error);
        }

        IReadOnlyList<DocumentLineAssetSelection> selections = selectionsResult.Value;

        if (selections.Count == 0)
        {
            issueSelectionsByDocumentId[document.Id] = [];
            return Result.Success<IReadOnlyList<Asset>>([]);
        }

        await assetKeyLock.AcquireAsync(selections.Select(selection => selection.AssetId), cancellationToken);

        List<Asset> assets = await LoadAssetsAsync(selections, cancellationToken);

        if (assets.Count != selections.Count)
        {
            Guid missingAssetId = selections
                .Select(selection => selection.AssetId)
                .Except(assets.Select(asset => asset.Id))
                .First();
            return Result.Failure<IReadOnlyList<Asset>>(AssetErrors.NotFound(missingAssetId));
        }

        var lineById = lines.ToDictionary(line => line.Id);

        foreach (DocumentLineAssetSelection selection in selections)
        {
            Asset asset = assets.First(candidate => candidate.Id == selection.AssetId);
            DocumentLine line = lineById[selection.DocumentLineId];

            if (asset.MaterialId != line.MaterialId)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotForLineMaterial(asset.Id, line.Id));
            }

            if (asset.WarehouseId != document.WarehouseId)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotInSourceWarehouse(asset.Id, document.WarehouseId));
            }
        }

        Guid[] assetIds = assets.Select(asset => asset.Id).ToArray();

        Guid? activeCustodyAssetId = await context.Custodies
            .AsNoTracking()
            .Where(custody => assetIds.Contains(custody.AssetId) && custody.Status == CustodyStatus.Active)
            .Select(custody => (Guid?)custody.AssetId)
            .FirstOrDefaultAsync(cancellationToken);

        if (activeCustodyAssetId.HasValue)
        {
            return Result.Failure<IReadOnlyList<Asset>>(DocumentLineAssetSelectionErrors.AssetNotInStock(activeCustodyAssetId.Value));
        }

        List<AssetMovementHistory> histories = await context.AssetMovementHistories
            .AsNoTracking()
            .Where(history => assetIds.Contains(history.AssetId))
            .ToListAsync(cancellationToken);

        foreach (Asset asset in assets)
        {
            AssetMovementHistory? latestHistory = histories
                .Where(history => history.AssetId == asset.Id)
                .OrderByDescending(history => history.MovedAtUtc)
                .ThenByDescending(history => history.Id)
                .FirstOrDefault();

            if (latestHistory?.MovementType is not (AssetMovementType.Received
                or AssetMovementType.Returned
                or AssetMovementType.OpeningRegistered))
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotInStock(asset.Id));
            }
        }

        issueSelectionsByDocumentId[document.Id] = assets;
        return Result.Success<IReadOnlyList<Asset>>(assets);
    }

    public async Task<Result<IReadOnlyList<AssetCustodySelection>>> LockAndValidateForReturnAsync(
        WarehouseDocument document,
        ReturnInfo returnInfo,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<DocumentLineAssetSelection>> selectionsResult =
            await LoadAndValidateCountsAsync(document.Id, lines, cancellationToken);

        if (selectionsResult.IsFailure)
        {
            return Result.Failure<IReadOnlyList<AssetCustodySelection>>(selectionsResult.Error);
        }

        IReadOnlyList<DocumentLineAssetSelection> selections = selectionsResult.Value;

        if (selections.Count == 0)
        {
            returnSelectionsByDocumentId[document.Id] = [];
            return Result.Success<IReadOnlyList<AssetCustodySelection>>([]);
        }

        await assetKeyLock.AcquireAsync(selections.Select(selection => selection.AssetId), cancellationToken);

        List<Asset> assets = await LoadAssetsAsync(selections, cancellationToken);

        if (assets.Count != selections.Count)
        {
            Guid missingAssetId = selections
                .Select(selection => selection.AssetId)
                .Except(assets.Select(asset => asset.Id))
                .First();
            return Result.Failure<IReadOnlyList<AssetCustodySelection>>(AssetErrors.NotFound(missingAssetId));
        }

        var lineById = lines.ToDictionary(line => line.Id);
        var assetById = assets.ToDictionary(asset => asset.Id);
        Guid[] assetIds = assets.Select(asset => asset.Id).ToArray();
        List<Custody> activeCustodies = await context.Custodies
            .Where(custody =>
                assetIds.Contains(custody.AssetId) &&
                custody.Status == CustodyStatus.Active &&
                custody.IssueDocumentId == returnInfo.OriginalIssueDocumentId)
            .ToListAsync(cancellationToken);

        foreach (DocumentLineAssetSelection selection in selections)
        {
            Asset asset = assetById[selection.AssetId];
            DocumentLine line = lineById[selection.DocumentLineId];

            if (asset.MaterialId != line.MaterialId)
            {
                return Result.Failure<IReadOnlyList<AssetCustodySelection>>(
                    DocumentLineAssetSelectionErrors.AssetNotForLineMaterial(asset.Id, line.Id));
            }

            if (asset.WarehouseId != document.WarehouseId)
            {
                return Result.Failure<IReadOnlyList<AssetCustodySelection>>(
                    DocumentLineAssetSelectionErrors.AssetNotInSourceWarehouse(asset.Id, document.WarehouseId));
            }
        }

        if (activeCustodies.Count != assets.Count)
        {
            Guid assetId = assetIds.Except(activeCustodies.Select(custody => custody.AssetId)).First();
            return Result.Failure<IReadOnlyList<AssetCustodySelection>>(
                DocumentLineAssetSelectionErrors.ActiveCustodyMismatch(
                    assetId,
                    returnInfo.OriginalIssueDocumentId));
        }

        var custodyByAssetId = activeCustodies.ToDictionary(custody => custody.AssetId);

        IReadOnlyList<AssetCustodySelection> result = assets
            .Select(asset => new AssetCustodySelection(asset, custodyByAssetId[asset.Id]))
            .ToList();
        returnSelectionsByDocumentId[document.Id] = result;
        return Result.Success(result);
    }

    /// <summary>
    /// Locks and validates the assets a Transfer moves out of the source warehouse (G-2). Eligibility
    /// is the asset's DERIVED status read from the <c>v_asset_current_status</c> view - InStock is the
    /// only state a Transfer may move.
    /// <para>
    /// R11 (decision D-RAE-01) defers individual asset transfer to v2, so in v1 a Transfer may not
    /// carry an Asset line at all: the submission validation refuses it before posting, and no
    /// <c>Transferred</c> movement can be written. This path is therefore unreachable in v1 and stays
    /// only as the v2 groundwork.
    /// </para>
    /// </summary>
    public async Task<Result<IReadOnlyList<Asset>>> LockAndValidateForTransferAsync(
        WarehouseDocument document,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<DocumentLineAssetSelection>> selectionsResult =
            await LoadAndValidateCountsAsync(document.Id, lines, cancellationToken);

        if (selectionsResult.IsFailure)
        {
            return Result.Failure<IReadOnlyList<Asset>>(selectionsResult.Error);
        }

        IReadOnlyList<DocumentLineAssetSelection> selections = selectionsResult.Value;

        if (selections.Count == 0)
        {
            transferSelectionsByDocumentId[document.Id] = [];
            return Result.Success<IReadOnlyList<Asset>>([]);
        }

        await assetKeyLock.AcquireAsync(selections.Select(selection => selection.AssetId), cancellationToken);

        // Tracked on purpose: ApplySideEffectsAsync relocates these SAME rows, and the change must be
        // flushed by the coordinator's SaveChanges. A no-tracking load would leave the WarehouseId
        // change (and the RowVersion concurrency token) invisible to EF.
        List<Asset> assets = await LoadAssetsAsync(selections, cancellationToken, tracking: true);

        if (assets.Count != selections.Count)
        {
            Guid missingAssetId = selections
                .Select(selection => selection.AssetId)
                .Except(assets.Select(asset => asset.Id))
                .First();
            return Result.Failure<IReadOnlyList<Asset>>(AssetErrors.NotFound(missingAssetId));
        }

        var lineById = lines.ToDictionary(line => line.Id);

        foreach (DocumentLineAssetSelection selection in selections)
        {
            Asset asset = assets.First(candidate => candidate.Id == selection.AssetId);
            DocumentLine line = lineById[selection.DocumentLineId];

            if (asset.MaterialId != line.MaterialId)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotForLineMaterial(asset.Id, line.Id));
            }

            if (asset.WarehouseId != document.WarehouseId)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotInSourceWarehouse(asset.Id, document.WarehouseId));
            }
        }

        Guid[] assetIds = assets.Select(asset => asset.Id).ToArray();

        Dictionary<Guid, AssetCurrentStatus> statuses = await context.AssetCurrentStatuses
            .AsNoTracking()
            .Where(view => assetIds.Contains(view.AssetId))
            .ToDictionaryAsync(view => view.AssetId, view => view.CurrentStatus, cancellationToken);

        foreach (Asset asset in assets)
        {
            if (!statuses.TryGetValue(asset.Id, out AssetCurrentStatus status) ||
                status != AssetCurrentStatus.InStock)
            {
                return Result.Failure<IReadOnlyList<Asset>>(
                    DocumentLineAssetSelectionErrors.AssetNotInStock(asset.Id));
            }
        }

        transferSelectionsByDocumentId[document.Id] = assets;
        return Result.Success<IReadOnlyList<Asset>>(assets);
    }

    /// <summary>Returns the Transfer selections previously locked and validated during Prepare.</summary>
    public IReadOnlyList<Asset> GetPreparedTransferSelections(Guid documentId) =>
        transferSelectionsByDocumentId.TryGetValue(documentId, out IReadOnlyList<Asset>? selections)
            ? selections
            : throw new InvalidOperationException(
                "Transfer asset selections must be prepared before applying posting side effects.");

    /// <summary>Returns the Issue selections previously locked and validated during Prepare.</summary>
    public IReadOnlyList<Asset> GetPreparedIssueSelections(Guid documentId) =>
        issueSelectionsByDocumentId.TryGetValue(documentId, out IReadOnlyList<Asset>? selections)
            ? selections
            : throw new InvalidOperationException(
                "Issue asset selections must be prepared before applying posting side effects.");

    /// <summary>Returns the Return selections previously locked and validated during Prepare.</summary>
    public IReadOnlyList<AssetCustodySelection> GetPreparedReturnSelections(Guid documentId) =>
        returnSelectionsByDocumentId.TryGetValue(documentId, out IReadOnlyList<AssetCustodySelection>? selections)
            ? selections
            : throw new InvalidOperationException(
                "Return asset selections must be prepared before applying posting side effects.");

    private async Task<Result<IReadOnlyList<DocumentLineAssetSelection>>> LoadAndValidateCountsAsync(
        Guid documentId,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        List<DocumentLineAssetSelection> selections = await context.DocumentLineAssetSelections
            .AsNoTracking()
            .Where(selection => selection.DocumentId == documentId)
            .ToListAsync(cancellationToken);
        var lineById = lines.ToDictionary(line => line.Id);

        foreach (DocumentLineAssetSelection selection in selections)
        {
            if (!lineById.TryGetValue(selection.DocumentLineId, out DocumentLine? line) ||
                line.LineType != DocumentLineType.Asset)
            {
                return Result.Failure<IReadOnlyList<DocumentLineAssetSelection>>(
                    DocumentLineAssetSelectionErrors.UnsupportedLineType(selection.DocumentLineId));
            }
        }

        foreach (DocumentLine assetLine in lines.Where(line => line.LineType == DocumentLineType.Asset))
        {
            int selectedCount = selections.Count(selection => selection.DocumentLineId == assetLine.Id);

            if (decimal.Truncate(assetLine.BaseQuantity) != assetLine.BaseQuantity ||
                selectedCount != decimal.ToInt32(assetLine.BaseQuantity))
            {
                return Result.Failure<IReadOnlyList<DocumentLineAssetSelection>>(
                    DocumentLineAssetSelectionErrors.CountMismatch(
                        assetLine.Id,
                        assetLine.BaseQuantity,
                        selectedCount));
            }
        }

        return selections;
    }

    private async Task<List<Asset>> LoadAssetsAsync(
        IReadOnlyList<DocumentLineAssetSelection> selections,
        CancellationToken cancellationToken,
        bool tracking = false)
    {
        Guid[] assetIds = selections.Select(selection => selection.AssetId).ToArray();

        IQueryable<Asset> query = context.Assets;

        if (!tracking)
        {
            query = query.AsNoTracking();
        }

        return await query
            .Where(asset => assetIds.Contains(asset.Id) && !asset.IsCancelled)
            .OrderBy(asset => asset.Id)
            .ToListAsync(cancellationToken);
    }
}

internal sealed record AssetCustodySelection(Asset Asset, Custody Custody);
