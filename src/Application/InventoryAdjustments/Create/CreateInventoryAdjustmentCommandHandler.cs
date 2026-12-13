using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.WarehouseDocuments;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Materials;
using Application.Abstractions.Warehouses;
using Application.DocumentLines;
using Application.WarehouseDocuments;
using Application.Warehouses;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryAdjustments.Create;

internal sealed class CreateInventoryAdjustmentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IWarehouseDocumentDraftFactory draftFactory,
    IDatabaseExceptionClassifier databaseExceptionClassifier,
    IApplicationTransaction transaction,
    ICapabilityCheckService capabilityCheckService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
    IWarehouseOperationLock warehouseOperationLock,
    IMaterialOperationLock materialLock)
    : ICommandHandler<CreateInventoryAdjustmentCommand, Guid>
{
    public async Task<Result<Guid>> Handle(CreateInventoryAdjustmentCommand command, CancellationToken cancellationToken)
    {
        if (!await AdjustmentWriteAuthorization.HasCreateAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, command.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        return await transaction.ExecuteAsync(ct => CreateInTransactionAsync(command, ct), cancellationToken);
    }

    private async Task<Result<Guid>> CreateInTransactionAsync(
        CreateInventoryAdjustmentCommand command,
        CancellationToken cancellationToken)
    {
        // One adjustment per count (ix_inventory_adjustments_count_id): map the conflict to the
        // domain error instead of leaking the unique violation as a 500. The pre-check handles the
        // common case; the caught-and-mapped violation below covers the write-write race.
        if (command.CountId is not null &&
            await context.InventoryAdjustments.AsNoTracking()
                .AnyAsync(item => item.CountId == command.CountId, cancellationToken))
        {
            return Result.Failure<Guid>(InventoryAdjustmentErrors.AlreadyExistsForCount(command.CountId.Value));
        }

        Result<WarehouseDocument> document = await draftFactory.CreateAsync(
            command.WarehouseId, DocumentType.Adjustment, cancellationToken);
        if (document.IsFailure)
        {
            return Result.Failure<Guid>(document.Error);
        }

        Result<InventoryAdjustment> adjustment = InventoryAdjustment.Create(
            document.Value.Id, command.CountId, command.Purpose, command.Reason);
        if (adjustment.IsFailure)
        {
            return Result.Failure<Guid>(adjustment.Error);
        }

        context.WarehouseDocuments.Add(document.Value);
        context.InventoryAdjustments.Add(adjustment.Value);

        var countedLines = new List<(Guid MaterialId, decimal Difference, string Reason)>();
        if (command.Lines is { Count: > 0 })
        {
            var seenMaterials = new HashSet<Guid>();
            foreach (AdjustmentDraftLine requestLine in command.Lines)
            {
                if (!seenMaterials.Add(requestLine.MaterialId))
                {
                    return Result.Failure<Guid>(AdjustmentLineErrors.Duplicate(document.Value.Id, requestLine.MaterialId));
                }

                Result<decimal> lineResult = await AddLineAsync(document.Value, requestLine, cancellationToken);
                if (lineResult.IsFailure)
                {
                    return Result.Failure<Guid>(lineResult.Error);
                }

                countedLines.Add((requestLine.MaterialId, lineResult.Value, requestLine.Reason));
            }

            Result mutation = document.Value.RegisterDetailMutation();
            if (mutation.IsFailure)
            {
                return Result.Failure<Guid>(mutation.Error);
            }
        }

        // Early mirror of the submission check (InventoryAdjustmentSubmissionValidator):
        // CountVariance lines are immutable once countId is set, so creation is the last
        // moment a wrong reason can be corrected without a dead-end draft. It runs even when
        // no lines were supplied: with zero lines the guard above is skipped, and an empty
        // draft would otherwise be created permanently stuck — new lines are refused as
        // CountLinkedImmutable and posting requires at least one line.
        if (command.Purpose == AdjustmentKind.CountVariance && command.CountId is { } varianceCountId)
        {
            Result varianceCheck = await EnsureCountVarianceMatchesAsync(
                varianceCountId, countedLines, cancellationToken);
            if (varianceCheck.IsFailure)
            {
                return Result.Failure<Guid>(varianceCheck.Error);
            }

            // A count with no variance lines would satisfy 0 == 0, and a zero-line draft still
            // can never gain lines or be posted, so an empty CountVariance draft is rejected
            // outright (DirectCorrection empty drafts stay legal — they are filled line by line).
            if (command.Lines is not { Count: > 0 })
            {
                return Result.Failure<Guid>(InventoryAdjustmentErrors.CountVarianceLinesRequired(varianceCountId));
            }
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (command.CountId is { } countId &&
                  databaseExceptionClassifier.IsUniqueConstraintViolation(
                      exception,
                      "ix_inventory_adjustments_count_id"))
        {
            return Result.Failure<Guid>(InventoryAdjustmentErrors.AlreadyExistsForCount(countId));
        }

        return document.Value.Id;
    }

    private async Task<Result<decimal>> AddLineAsync(
        WarehouseDocument document,
        AdjustmentDraftLine requestLine,
        CancellationToken cancellationToken)
    {
        await warehouseOperationLock.AcquireAsync([document.WarehouseId], cancellationToken);
        await materialLock.AcquireAsync([requestLine.MaterialId], cancellationToken);

        if (requestLine.AssetId is not null)
        {
            return Result.Failure<decimal>(AdjustmentLineErrors.AssetQuantityAdjustmentNotSupported);
        }

        Result<DocumentLineCatalogContext> catalogResult = await DocumentLineCatalogResolver.ResolveAsync(
            context, requestLine.MaterialId, null, cancellationToken);
        if (catalogResult.IsFailure)
        {
            return Result.Failure<decimal>(catalogResult.Error);
        }

        DocumentLineCatalogContext catalog = catalogResult.Value;
        Result capabilityResult = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, catalog.MaterialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
        if (capabilityResult.IsFailure)
        {
            return Result.Failure<decimal>(capabilityResult.Error);
        }

        if (catalog.Material.IsAssetTracked)
        {
            return Result.Failure<decimal>(AdjustmentLineErrors.AssetQuantityAdjustmentNotSupported);
        }

        Result<decimal> baseQuantity = BaseQuantityCalculator.Calculate(
            requestLine.MaterialId, Math.Abs(requestLine.QuantityDelta), null,
            catalog.BaseUnitId, catalog.Conversion);
        if (baseQuantity.IsFailure)
        {
            return Result.Failure<decimal>(baseQuantity.Error);
        }

        decimal signedBaseDifference = Math.Sign(requestLine.QuantityDelta) * baseQuantity.Value;
        var lineId = Guid.NewGuid();
        Result<DocumentLineProvenance> provenance = catalog.CaptureProvenance();
        if (provenance.IsFailure)
        {
            return Result.Failure<decimal>(provenance.Error);
        }

        Result<DocumentLine> line = DocumentLine.Create(
            lineId, document.Id, requestLine.MaterialId, DocumentLineType.Normal,
            Math.Abs(requestLine.QuantityDelta), null, baseQuantity.Value,
            null, null, null, provenance: provenance.Value);
        Result<AdjustmentLine> adjustmentLine = AdjustmentLine.Create(
            lineId, document.Id, signedBaseDifference, requestLine.Reason);
        if (line.IsFailure || adjustmentLine.IsFailure)
        {
            return line.IsFailure ? Result.Failure<decimal>(line.Error) : Result.Failure<decimal>(adjustmentLine.Error);
        }

        context.DocumentLines.Add(line.Value);
        context.AdjustmentLines.Add(adjustmentLine.Value);
        return Result.Success(signedBaseDifference);
    }

    /// <summary>
    /// Creation-time mirror of the posting check in
    /// <see cref="InventoryAdjustmentSubmissionValidator"/>: keep the two rules byte-for-byte
    /// equivalent or they disagree about which drafts are valid.
    /// </summary>
    private async Task<Result> EnsureCountVarianceMatchesAsync(
        Guid countId,
        List<(Guid MaterialId, decimal Difference, string Reason)> countedLines,
        CancellationToken cancellationToken)
    {
        InventoryCountStatus? countStatus = await context.InventoryCounts.AsNoTracking()
            .Where(item => item.Id == countId)
            .Select(item => (InventoryCountStatus?)item.Status)
            .SingleOrDefaultAsync(cancellationToken);
        if (countStatus != InventoryCountStatus.Closed)
        {
            return Result.Failure(InventoryAdjustmentErrors.CountSourceDrifted(countId));
        }

        var expected = await context.InventoryCountLines.AsNoTracking()
            .Where(item => item.CountId == countId && item.AssetId == null &&
                item.Difference != null && item.Difference != 0)
            .Select(item => new { item.MaterialId, Difference = item.Difference!.Value, item.VarianceReason })
            .ToListAsync(cancellationToken);
        var countedLinesByMaterial = countedLines.ToDictionary(item => item.MaterialId);
        if (expected.Count == countedLines.Count && expected.All(source => countedLines.Any(item =>
                item.MaterialId == source.MaterialId && item.Difference == source.Difference &&
                item.Reason == source.VarianceReason)))
        {
            return Result.Success();
        }

        // The accept/reject decision above stays byte-identical to the posting-time rule;
        // the classification below only explains WHICH drafts fail, and why. Count lines are
        // unique per material (ix_inventory_count_lines_count_id_material_id) and adjustment
        // lines are unique per material (the duplicate check above), so every material that
        // agrees on at least one line pair is fully reconciled.
        var expectedByMaterial = expected
            .GroupBy(item => item.MaterialId)
            .ToDictionary(item => item.Key, items => items.First());
        var expectedMaterials = expectedByMaterial.Keys.ToHashSet();

        Guid[] missingMaterialIds = expectedByMaterial.Keys
            .Where(materialId => !countedLinesByMaterial.ContainsKey(materialId))
            .ToArray();
        Guid[] extraMaterialIds = countedLinesByMaterial.Keys
            .Where(materialId => !expectedMaterials.Contains(materialId))
            .ToArray();

        var mismatchedLines = new List<InventoryAdjustmentErrors.CountVarianceLineMismatch>();
        foreach ((Guid materialId, decimal difference, string reason) in countedLines)
        {
            if (expectedByMaterial.TryGetValue(materialId, out var countLine) &&
                (countLine.Difference != difference || countLine.VarianceReason != reason))
            {
                mismatchedLines.Add(new InventoryAdjustmentErrors.CountVarianceLineMismatch(
                    materialId, countLine.Difference, countLine.VarianceReason, difference, reason));
            }
        }

        return Result.Failure(InventoryAdjustmentErrors.CountVarianceMismatch(
            countId, missingMaterialIds, extraMaterialIds, mismatchedLines));
    }
}
