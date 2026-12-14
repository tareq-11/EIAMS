using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

/// <summary>
/// Refuses reversal of a posted Opening document when subsequent operational or historical
/// references depend on it (PRD §6.12, D-OPEN-02), and compensates the assets the Opening
/// registered when reversal is safe.
/// </summary>
/// <remarks>
/// <para>
/// An Opening document is the source of truth for the warehouse's initial stock and for the
/// asset identities of every Asset it introduced. Subsequent Receiving, Issue, Transfer,
/// Adjustment, Asset issue and Custody history may already cite those movements or assets.
/// Silently reversing the Opening would orphan those references and corrupt the audit trail.
/// </para>
/// <para>
/// This is the single reversal side-effect strategy for <see cref="DocumentType.Opening"/>: it owns
/// both the dependency guard and the asset cleanup, because
/// <c>ReversalPostingStrategy</c> resolves exactly one strategy per source document type. When
/// reversal would be unsafe it surfaces
/// <see cref="OpeningDocumentErrors.OpeningReversalBlockedByDownstream"/> with the counts of the
/// dependent records so the UI can show the user a clear remediation: issue compensating
/// Adjustment documents instead. When it is safe, <see cref="ApplyAsync"/> removes the assets the
/// Opening introduced.
/// </para>
/// </remarks>
internal sealed class OpeningReversalGuardSideEffectStrategy(IApplicationDbContext dbContext)
    : IDocumentReversalSideEffectStrategy
{
    private static readonly DocumentType[] SupportedTypes = [DocumentType.Opening];

    public IReadOnlyCollection<DocumentType> DocumentTypes => SupportedTypes;

    public async Task<Result> ValidateAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        CancellationToken cancellationToken)
    {
        // Defensive: only Opening documents are guarded here. The dispatcher should never
        // hand us a non-Opening source, but the check keeps the contract self-evident.
        if (source.DocumentType != DocumentType.Opening)
        {
            return Result.Success();
        }

        // Any subsequent StockMovement (Receiving, Issue, Transfer, Adjustment, etc.) for
        // the same warehouse, on the same material as one of the Opening lines, is a
        // downstream reference that would be corrupted by deleting the source Opening.
        int downstreamMovementCount = await dbContext.StockMovements
            .AsNoTracking()
            .Where(movement => movement.DocumentId != source.Id
                              && movement.DocumentId != reversal.Id
                              && movement.WarehouseId == source.WarehouseId
                              && movement.MovementType != MovementType.Opening)
            .Join(
                dbContext.DocumentLines.AsNoTracking().Where(line => line.DocumentId == source.Id),
                movement => movement.MaterialId,
                line => line.MaterialId,
                (_, _) => 1)
            .CountAsync(cancellationToken);

        // Any Asset registered by the Opening document whose movement history shows it has
        // since been issued, transferred, returned, or disposed is also a downstream
        // reference the reversal would orphan.
        IQueryable<Guid> openingRegistrationAssetIds = dbContext.AssetMovementHistories
            .AsNoTracking()
            .Where(history =>
                history.DocumentId == source.Id
                && history.MovementType == AssetMovementType.OpeningRegistered)
            .Select(history => history.AssetId);

        int downstreamAssetIssueCount = await dbContext.AssetMovementHistories
            .AsNoTracking()
            .Where(history =>
                history.MovementType != AssetMovementType.OpeningRegistered
                && (history.MovementType == AssetMovementType.Issued
                    || history.MovementType == AssetMovementType.Transferred
                    || history.MovementType == AssetMovementType.Returned
                    || history.MovementType == AssetMovementType.Disposed)
                && openingRegistrationAssetIds.Contains(history.AssetId))
            .CountAsync(cancellationToken);

        // BE-INF-BUG-004: rows that reference a to-be-deleted asset through a Restrict FK
        // (custodies, document-line asset selections, inventory-count lines) would make the
        // deletion fail with a raw rollback instead of this domain refusal.
        List<Asset> sourceAssets = await LoadSourceAssetsAsync(source.Id, cancellationToken);
        int dependentReferenceCount = await CountAssetDependentReferencesAsync(
            sourceAssets, cancellationToken);

        if (downstreamMovementCount == 0
            && downstreamAssetIssueCount == 0
            && dependentReferenceCount == 0)
        {
            return Result.Success();
        }

        return Result.Failure(
            OpeningDocumentErrors.OpeningReversalBlockedByDownstream(
                source.Id,
                source.WarehouseId,
                downstreamMovementCount,
                downstreamAssetIssueCount + dependentReferenceCount));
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
        // the asset cleanup the Opening's reversal requires, because the resolver allows exactly one
        // owner per DocumentType and a second cleanup strategy cannot also claim Opening.
        if (source.DocumentType != DocumentType.Opening)
        {
            return Result.Success();
        }

        List<Asset> assets = await LoadSourceAssetsAsync(source.Id, cancellationToken);

        // Last-line guard (BE-INF-BUG-004): ValidateAsync already refused dependents, but a
        // dependent row appearing between validation and apply must still surface as the same
        // domain refusal here - before any asset is cancelled and before the
        // initialization state is reversed below.
        int dependentReferenceCount = await CountAssetDependentReferencesAsync(
            assets, cancellationToken);
        if (dependentReferenceCount > 0)
        {
            return Result.Failure(
                OpeningDocumentErrors.OpeningReversalBlockedByDownstream(
                    source.Id,
                    source.WarehouseId,
                    downstreamMovementCount: 0,
                    dependentReferenceCount));
        }

        foreach (Asset asset in assets)
        {
            asset.CancelRegistration();
            Result<AssetMovementHistory> movementResult = AssetMovementHistory.Create(
                Guid.NewGuid(),
                asset.Id,
                source.Id,
                AssetMovementType.RegistrationReversed,
                postedAtUtc);
            if (movementResult.IsFailure)
            {
                return Result.Failure(movementResult.Error);
            }

            dbContext.AssetMovementHistories.Add(movementResult.Value);
        }

        // BE-INF-BUG-002: reversing the Opening must also reverse the warehouse-level
        // initialization state, otherwise it stays Initialized forever and falsely reports
        // the warehouse as initialized. Tracked load so MarkReversed persists in the same
        // transaction/SaveChanges as the reversal.
        WarehouseInitializationState? state = await dbContext.WarehouseInitializationStates
            .FirstOrDefaultAsync(
                item => item.WarehouseId == source.WarehouseId,
                cancellationToken);

        if (state is not null)
        {
            Result reversedResult = state.MarkReversed(postedAtUtc, postedBy);
            if (reversedResult.IsFailure)
            {
                return reversedResult;
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Counts rows referencing any of <paramref name="assets"/> through the three Restrict FKs
    /// to Asset. Any row counts - for custodies that includes Closed rows, not only Active:
    /// the FK configuration has no status filter (unlike the partial unique index on Active
    /// custodies), a Closed custody is historical and reopenable, and it would still violate
    /// the FK on deletion. Document-line selections and inventory-count lines have no status
    /// either, so any referencing row blocks.
    /// </summary>
    private async Task<int> CountAssetDependentReferencesAsync(
        List<Asset> assets,
        CancellationToken cancellationToken)
    {
        if (assets.Count == 0)
        {
            return 0;
        }

        Guid[] assetIds = assets.Select(asset => asset.Id).Distinct().ToArray();

        int custodyCount = await dbContext.Custodies
            .AsNoTracking()
            .CountAsync(custody => assetIds.Contains(custody.AssetId), cancellationToken);

        int selectionCount = await dbContext.DocumentLineAssetSelections
            .AsNoTracking()
            .CountAsync(selection => assetIds.Contains(selection.AssetId), cancellationToken);

        int countLineCount = await dbContext.InventoryCountLines
            .AsNoTracking()
            .CountAsync(
                line => line.AssetId != null && assetIds.Contains(line.AssetId.Value),
                cancellationToken);

        return custodyCount + selectionCount + countLineCount;
    }

    private async Task<List<Asset>> LoadSourceAssetsAsync(
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        // OpeningPostingStrategy creates its assets through IReceivedAssetFactory, which stamps
        // ReceiptLineId with the Opening line that introduced them, so the assets of an Opening are
        // identified by ReceiptLineId exactly as a Receiving's are - not by the OpeningRegistered
        // movement history the guard above consults.
        Guid[] sourceLineIds = await dbContext.DocumentLines
            .Where(line => line.DocumentId == sourceDocumentId)
            .Select(line => line.Id)
            .ToArrayAsync(cancellationToken);

        return await dbContext.Assets
            .Where(asset => asset.ReceiptLineId != null && sourceLineIds.Contains(asset.ReceiptLineId.Value))
            .ToListAsync(cancellationToken);
    }
}
