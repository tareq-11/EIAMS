using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

/// <summary>
/// Refuses reversal of a posted Opening document when subsequent operational or historical
/// references depend on it (PRD §6.12, D-OPEN-02).
/// </summary>
/// <remarks>
/// <para>
/// An Opening document is the source of truth for the warehouse's initial stock and for the
/// asset identities of every Asset it introduced. Subsequent Receiving, Issue, Transfer,
/// Adjustment, Asset issue and Custody history may already cite those movements or assets.
/// Silently reversing the Opening would orphan those references and corrupt the audit trail.
/// </para>
/// <para>
/// When reversal would be unsafe this strategy surfaces
/// <see cref="OpeningDocumentErrors.OpeningReversalBlockedByDownstream"/> with the counts of
/// the dependent records so the UI can show the user a clear remediation: issue compensating
/// Adjustment documents instead.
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

        if (downstreamMovementCount == 0 && downstreamAssetIssueCount == 0)
        {
            return Result.Success();
        }

        return Result.Failure(
            OpeningDocumentErrors.OpeningReversalBlockedByDownstream(
                source.Id,
                source.WarehouseId,
                downstreamMovementCount,
                downstreamAssetIssueCount));
    }

    public Task<Result> ApplyAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        Guid postedBy,
        DateTime postedAtUtc,
        CancellationToken cancellationToken)
    {
        // This strategy is a guard only - it has no side effects to apply. The generic
        // ReversalPostingStrategy still negates the source movements and marks the source
        // Reversed; this guard exists to fail-closed before those compensating movements
        // are written.
        return Task.FromResult(Result.Success());
    }
}
