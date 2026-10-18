using Application.Abstractions.Assets;
using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

/// <summary>
/// Refuses reversal of a posted Receiving document once any part of the received goods has been
/// issued, transferred out, or adjusted downstream (decision G-1, PRD §6.12), and compensates the
/// assets the receipt registered when reversal is safe.
/// </summary>
/// <remarks>
/// <para>
/// A Receiving document is the source of truth for goods it brought into the warehouse. Later
/// outbound movements (an Issue, a TransferOut, or an AdjustmentOut) for the same warehouse and
/// material - posted at or after the receipt - consume those goods; silently reversing the
/// Receiving would orphan those movements and corrupt the ledger. The stock-movement check runs
/// even when the receipt created no assets, which is the exact case that a pure asset-usage check
/// misses.
/// </para>
/// <para>
/// This is the single reversal side-effect strategy for <see cref="DocumentType.Receiving"/>: it
/// owns both the dependency guard and the asset cleanup, because
/// <c>ReversalPostingStrategy</c> resolves exactly one strategy per source document type. When
/// reversal would be unsafe it surfaces
/// <see cref="WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream"/> with the counts of the
/// dependent records so the UI can direct the user to compensating Adjustment documents; when it is
/// safe, <see cref="ApplyAsync"/> removes the assets the receipt created.
/// </para>
/// </remarks>
internal sealed class ReceivingReversalGuardSideEffectStrategy(
    IApplicationDbContext dbContext,
    IAssetUsageChecker assetUsageChecker)
    : IDocumentReversalSideEffectStrategy
{
    private static readonly DocumentType[] SupportedTypes = [DocumentType.Receiving];

    public IReadOnlyCollection<DocumentType> DocumentTypes => SupportedTypes;

    public async Task<Result> ValidateAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        CancellationToken cancellationToken)
    {
        // Defensive: only Receiving documents are guarded here. The dispatcher should never hand us
        // a non-Receiving source, but the check keeps the contract self-evident.
        if (source.DocumentType != DocumentType.Receiving)
        {
            return Result.Success();
        }

        // Fail closed: a posted source must always have a reliable posting boundary and at least one
        // line. If either is missing the dependency scope cannot be proven safe, so block.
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

        Guid[] materialIds = sourceLines.Select(line => line.MaterialId).Distinct().ToArray();
        MovementType[] outboundMovementTypes = AssetDownstreamUsageRules.OutboundMovementTypes.ToArray();

        // (a) Any subsequent outbound movement for the same warehouse, on the same material as one of
        // the Receiving lines, is a downstream consumer. This must be computed even when the receipt
        // created no assets - the asset-only check used to be the whole gate for Receiving.
        int downstreamMovementCount = await dbContext.StockMovements
            .AsNoTracking()
            .Where(movement =>
                movement.DocumentId != source.Id
                && movement.DocumentId != reversal.Id
                && movement.WarehouseId == source.WarehouseId
                && materialIds.Contains(movement.MaterialId)
                && movement.PostedAtUtc >= source.PostedAtUtc.Value
                && movement.QuantityDelta < 0
                && outboundMovementTypes.Contains(movement.MovementType))
            .CountAsync(cancellationToken);

        // (b) Any asset the Receiving registered (its ReceiptLineId points at one of the source
        // lines) whose movement history shows downstream usage is also a dependent reference.
        List<Asset> sourceAssets = await LoadSourceAssetsAsync(source.Id, cancellationToken);

        int downstreamAssetCount = sourceAssets.Count > 0
            && await assetUsageChecker.HasDownstreamUsageAsync(
                sourceAssets,
                source,
                reversal.Id,
                cancellationToken)
            ? sourceAssets.Count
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
        // Guard-only for the source document's state: the generic ReversalPostingStrategy negates
        // the source movements and marks the source Reversed. This strategy additionally performs
        // the asset cleanup the receipt's reversal requires, because the resolver allows exactly one
        // owner per DocumentType and a second cleanup strategy cannot also claim Receiving.
        if (source.DocumentType != DocumentType.Receiving)
        {
            return Result.Success();
        }

        List<Asset> assets = await LoadSourceAssetsAsync(source.Id, cancellationToken);
        dbContext.Assets.RemoveRange(assets);

        return Result.Success();
    }

    private async Task<List<Asset>> LoadSourceAssetsAsync(
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        Guid[] sourceLineIds = await dbContext.DocumentLines
            .Where(line => line.DocumentId == sourceDocumentId)
            .Select(line => line.Id)
            .ToArrayAsync(cancellationToken);

        return await dbContext.Assets
            .Where(asset => asset.ReceiptLineId != null && sourceLineIds.Contains(asset.ReceiptLineId.Value))
            .ToListAsync(cancellationToken);
    }

    private static Result Blocked(WarehouseDocument source, int movementCount, int assetCount) =>
        Result.Failure(WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream(
            source.Id,
            source.WarehouseId,
            movementCount,
            assetCount));
}
