using Application.Abstractions.Assets;
using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

/// <summary>
/// Refuses reversal of a posted Transfer document once any asset the transfer moved has been used
/// downstream (G-2), and relocates those assets back to the source warehouse when reversal is safe.
/// </summary>
/// <remarks>
/// <para>
/// A Transfer relocates EXISTING asset rows from the source to the destination warehouse. The generic
/// <c>ReversalPostingStrategy</c> negates both stock movements, but it cannot relocate assets, so this
/// strategy owns both the guard and the asset relocation - exactly one reversal strategy may claim
/// <see cref="DocumentType.Transfer"/>.
/// </para>
/// <para>
/// The guard fails closed. Each asset the transfer moved must still be exactly where the transfer left
/// it: its latest asset movement is THIS document's <see cref="AssetMovementType.Transferred"/>, it
/// carries no active custody, and its DERIVED status is not <see cref="AssetCurrentStatus.Disposed"/>.
/// A conservative material-level stock-movement check (shared with the Receiving guard) is applied on
/// top. When reversal would be unsafe it surfaces
/// <see cref="WarehouseDocumentErrors.TransferReversalBlockedByDownstream"/> so the UI can direct the
/// user to a compensating Adjustment document.
/// </para>
/// </remarks>
internal sealed class TransferReversalGuardSideEffectStrategy(
    IApplicationDbContext dbContext,
    IAssetUsageChecker assetUsageChecker)
    : IDocumentReversalSideEffectStrategy
{
    private static readonly DocumentType[] SupportedTypes = [DocumentType.Transfer];

    public IReadOnlyCollection<DocumentType> DocumentTypes => SupportedTypes;

    public async Task<Result> ValidateAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        CancellationToken cancellationToken)
    {
        // Defensive: only Transfer documents are guarded here. The dispatcher should never hand us a
        // non-Transfer source, but the check keeps the contract self-evident.
        if (source.DocumentType != DocumentType.Transfer)
        {
            return Result.Success();
        }

        // Fail closed: a posted source must always have a reliable posting boundary and at least one
        // line. If either is missing the scope cannot be proven safe, so block.
        if (source.PostedAtUtc is null)
        {
            return Blocked(source, movementCount: 0, assetCount: 0);
        }

        List<DocumentLine> sourceLines = await dbContext.DocumentLines
            .AsNoTracking()
            .Where(line => line.DocumentId == source.Id)
            .ToListAsync(cancellationToken);

        if (sourceLines.Count == 0)
        {
            return Blocked(source, movementCount: 0, assetCount: 0);
        }

        Guid[] movedAssetIds = await LoadMovedAssetIdsAsync(source.Id, cancellationToken);

        int downstreamAssetCount = await CountMovedOnAssetsAsync(movedAssetIds, source.Id, cancellationToken);

        // Conservative material-level stock-movement check: any later outbound movement in the source
        // warehouse for the transferred materials depends on this transfer, mirroring the Receiving
        // guard. It is an additional backstop; the per-asset check above is what catches a moved asset
        // being issued from the destination warehouse.
        List<Asset> movedAssets = movedAssetIds.Length == 0
            ? []
            : await dbContext.Assets
                .AsNoTracking()
                .Where(asset => movedAssetIds.Contains(asset.Id))
                .ToListAsync(cancellationToken);

        int downstreamMovementCount = movedAssets.Count > 0
            && await assetUsageChecker.HasDownstreamUsageAsync(movedAssets, source, reversal.Id, cancellationToken)
            ? 1
            : 0;

        if (downstreamMovementCount == 0 && downstreamAssetCount == 0)
        {
            return Result.Success();
        }

        return Blocked(source, downstreamMovementCount, downstreamAssetCount);
    }

    public async Task<Result> ApplyAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        Guid postedBy,
        DateTime postedAtUtc,
        CancellationToken cancellationToken)
    {
        // The generic ReversalPostingStrategy negates the source movements and marks the source
        // Reversed. This strategy additionally relocates the moved asset rows back to the source
        // warehouse in the ONE transaction. The asset identity is preserved; only WarehouseId changes.
        if (source.DocumentType != DocumentType.Transfer)
        {
            return Result.Success();
        }

        Guid[] movedAssetIds = await LoadMovedAssetIdsAsync(source.Id, cancellationToken);

        List<Asset> assets = await dbContext.Assets
            .Where(asset => movedAssetIds.Contains(asset.Id))
            .ToListAsync(cancellationToken);

        foreach (Asset asset in assets)
        {
            Result moveResult = asset.MoveToWarehouse(source.WarehouseId);

            if (moveResult.IsFailure)
            {
                return moveResult;
            }

            Result<AssetMovementHistory> historyResult = AssetMovementHistory.Create(
                Guid.NewGuid(),
                asset.Id,
                reversal.Id,
                AssetMovementType.Transferred,
                postedAtUtc);

            if (historyResult.IsFailure)
            {
                return historyResult;
            }

            dbContext.AssetMovementHistories.Add(historyResult.Value);
        }

        return Result.Success();
    }

    private async Task<Guid[]> LoadMovedAssetIdsAsync(Guid sourceDocumentId, CancellationToken cancellationToken) =>
        await dbContext.AssetMovementHistories
            .AsNoTracking()
            .Where(history =>
                history.DocumentId == sourceDocumentId
                && history.MovementType == AssetMovementType.Transferred)
            .Select(history => history.AssetId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

    private async Task<int> CountMovedOnAssetsAsync(
        Guid[] movedAssetIds,
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        if (movedAssetIds.Length == 0)
        {
            return 0;
        }

        List<AssetMovementHistory> histories = await dbContext.AssetMovementHistories
            .AsNoTracking()
            .Where(history => movedAssetIds.Contains(history.AssetId))
            .ToListAsync(cancellationToken);

        var blocked = new HashSet<Guid>();

        foreach (Guid assetId in movedAssetIds)
        {
            AssetMovementHistory? latest = histories
                .Where(history => history.AssetId == assetId)
                .OrderByDescending(history => history.MovedAtUtc)
                .ThenByDescending(history => history.Id)
                .FirstOrDefault();

            if (latest is null
                || latest.DocumentId != sourceDocumentId
                || latest.MovementType != AssetMovementType.Transferred)
            {
                blocked.Add(assetId);
            }
        }

        Guid[] activeCustodyAssetIds = await dbContext.Custodies
            .AsNoTracking()
            .Where(custody => movedAssetIds.Contains(custody.AssetId) && custody.Status == CustodyStatus.Active)
            .Select(custody => custody.AssetId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        foreach (Guid assetId in activeCustodyAssetIds)
        {
            blocked.Add(assetId);
        }

        Guid[] disposedAssetIds = await dbContext.AssetCurrentStatuses
            .AsNoTracking()
            .Where(view => movedAssetIds.Contains(view.AssetId) && view.CurrentStatus == AssetCurrentStatus.Disposed)
            .Select(view => view.AssetId)
            .ToArrayAsync(cancellationToken);

        foreach (Guid assetId in disposedAssetIds)
        {
            blocked.Add(assetId);
        }

        return blocked.Count;
    }

    private static Result Blocked(WarehouseDocument source, int movementCount, int assetCount) =>
        Result.Failure(WarehouseDocumentErrors.TransferReversalBlockedByDownstream(
            source.Id,
            source.WarehouseId,
            movementCount,
            assetCount));
}
