using Application.Abstractions.Data;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseDocuments.Opening;

internal sealed class OpeningSubmissionValidator(IApplicationDbContext context)
    : IDocumentSubmissionValidator
{
    public DocumentType DocumentType => DocumentType.Opening;

    public async Task<Result> ValidateAsync(
        WarehouseDocument document,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        // PRD §6.6: every Initial line must carry a strictly positive base quantity.
        DocumentLine? nonPositiveLine = lines.FirstOrDefault(line => line.BaseQuantity <= 0);

        if (nonPositiveLine is not null)
        {
            return Result.Failure(OpeningDocumentErrors.OpeningQuantityMustBePositive(
                document.Id,
                nonPositiveLine.Id,
                nonPositiveLine.BaseQuantity));
        }

        // PRD §6.4: as-of date is required to submit an Opening document.
        if (document.OpeningAsOfDate is null)
        {
            return Result.Failure(OpeningDocumentErrors.OpeningAsOfDateRequired(document.Id));
        }

        // CONFLICT-104 / PRD §6.3: OpeningType.Correction is superseded.
        DocumentLine? correctionLine = lines.FirstOrDefault(line => line.OpeningType == OpeningType.Correction);

        if (correctionLine is not null)
        {
            return Result.Failure(OpeningDocumentErrors.CorrectionRequiresAdjustment(
                document.Id,
                correctionLine.Id));
        }

        Guid? duplicateMaterialId = lines
            .GroupBy(line => line.MaterialId)
            .Where(group => group.Count() > 1)
            .Select(group => (Guid?)group.Key)
            .FirstOrDefault();

        if (duplicateMaterialId is not null)
        {
            return Result.Failure(OpeningDocumentErrors.DuplicateMaterial(
                document.Id,
                duplicateMaterialId.Value));
        }

        // PRD §6.2 / D-OPEN-02: warehouse-level one-time initialization state.
        // BE-FIX-J Item 1: mirror the posting disposition check - load ANY existing state
        // row, whatever its disposition. Filtering to Initialized let a Reversed row submit
        // successfully and only fail 409 at posting; every existing row (Initialized real,
        // Initialized zero-stock, or Reversed) now rejects here with the same
        // WarehouseAlreadyInitialized error posting uses.
        WarehouseInitializationState? existingState = await context.WarehouseInitializationStates
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.WarehouseId == document.WarehouseId,
                cancellationToken);

        if (existingState is not null)
        {
            return Result.Failure(OpeningDocumentErrors.WarehouseAlreadyInitialized(
                document.WarehouseId,
                existingState.AsOfDate,
                existingState.IsZeroStock));
        }

        // PRD §6.2: per-(warehouse, material) one-time guard.
        Guid[] materialIds = lines.Select(line => line.MaterialId).ToArray();

        Guid? initializedMaterialId = await context.StockMovements
            .AsNoTracking()
            .Where(movement =>
                movement.WarehouseId == document.WarehouseId &&
                materialIds.Contains(movement.MaterialId))
            .Select(movement => (Guid?)movement.MaterialId)
            .FirstOrDefaultAsync(cancellationToken);

        return initializedMaterialId is null
            ? Result.Success()
            : Result.Failure(OpeningDocumentErrors.AlreadyInitialized(
                document.WarehouseId,
                initializedMaterialId.Value));
    }
}
