using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

internal sealed class AdjustmentReversalSideEffectStrategy(IApplicationDbContext dbContext)
    : IDocumentReversalSideEffectStrategy
{
    public IReadOnlyCollection<DocumentType> DocumentTypes { get; } = [DocumentType.Adjustment];

    public async Task<Result> ValidateAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        CancellationToken cancellationToken)
    {
        InventoryAdjustment? adjustment = await dbContext.InventoryAdjustments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == source.Id, cancellationToken);
        if (adjustment is null)
        {
            return Result.Failure(InventoryAdjustmentErrors.Required(source.Id));
        }

        return adjustment.AdjustmentKind switch
        {
            AdjustmentKind.Disposal => Result.Failure(InventoryAdjustmentErrors.DisposalReversalNotAllowed(source.Id)),
            AdjustmentKind.CountVariance or AdjustmentKind.DirectCorrection => Result.Success(),
            _ => Result.Failure(InventoryAdjustmentErrors.KindInvalid)
        };
    }

    public async Task<Result> ApplyAsync(
        WarehouseDocument source,
        WarehouseDocument reversal,
        Guid postedBy,
        DateTime postedAtUtc,
        CancellationToken cancellationToken)
    {
        InventoryAdjustment? adjustment = await dbContext.InventoryAdjustments
            .SingleOrDefaultAsync(item => item.Id == source.Id, cancellationToken);
        if (adjustment is null)
        {
            return Result.Failure(InventoryAdjustmentErrors.Required(source.Id));
        }

        // The reversal document is an Adjustment in its own right; without an inventory_adjustments
        // row it is invisible to GET /adjustments/{id} and the adjustment list. Its kind is
        // deliberately DirectCorrection, never the source kind: a CountVariance row must reference
        // its count and the count is already claimed by the source (unique index on count_id).
        List<AdjustmentLine> sourceLines = await dbContext.AdjustmentLines.AsNoTracking()
            .Where(item => item.AdjustmentId == source.Id)
            .ToListAsync(cancellationToken);
        List<DocumentLine> reversalLines = await dbContext.DocumentLines.AsNoTracking()
            .Where(item => item.DocumentId == reversal.Id)
            .ToListAsync(cancellationToken);

        string reason = string.IsNullOrWhiteSpace(reversal.PendingLifecycleReason)
            ? adjustment.Reason
            : reversal.PendingLifecycleReason;
        Result<InventoryAdjustment> reversalAdjustment = InventoryAdjustment.Create(
            reversal.Id, null, AdjustmentKind.DirectCorrection, reason);
        if (reversalAdjustment.IsFailure)
        {
            return Result.Failure(reversalAdjustment.Error);
        }

        Result posted = reversalAdjustment.Value.MarkPosted();
        if (posted.IsFailure)
        {
            return Result.Failure(posted.Error);
        }

        foreach (DocumentLine reversalLine in reversalLines)
        {
            AdjustmentLine? sourceDetail = reversalLine.SourceLineId is null
                ? null
                : sourceLines.SingleOrDefault(item => item.Id == reversalLine.SourceLineId);
            if (sourceDetail is null)
            {
                return Result.Failure(WarehouseDocumentErrors.ReversalLineMismatch(reversal.Id));
            }

            Result<AdjustmentLine> line = AdjustmentLine.Create(
                reversalLine.Id, reversal.Id, -sourceDetail.Difference, sourceDetail.Reason);
            if (line.IsFailure)
            {
                return Result.Failure(line.Error);
            }

            dbContext.AdjustmentLines.Add(line.Value);
        }

        dbContext.InventoryAdjustments.Add(reversalAdjustment.Value);

        return adjustment.MarkReversed();
    }
}
