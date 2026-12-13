using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Application.Abstractions.Warehouses;
using Application.Abstractions.WarehouseDocuments;
using Application.DocumentLines;
using Application.WarehouseDocuments;
using Application.Warehouses;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryAdjustments.UpdateDraft;

/// <summary>
/// Full-draft update of an adjustment (PUT /api/v1/adjustments/{id}): syncs the line set with
/// the payload and optionally updates the reason, in one transaction. Line mutations stay
/// guarded by <see cref="AdjustmentLineMutationGuard"/>, so a count-linked or disposal draft
/// can only have its reason changed (and echoing its lines back is a no-op).
/// </summary>
internal sealed class UpdateAdjustmentDraftCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    ICapabilityCheckService capabilityCheckService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<UpdateAdjustmentDraftCommand, Guid>
{
    public async Task<Result<Guid>> Handle(UpdateAdjustmentDraftCommand command, CancellationToken cancellationToken)
        => await transaction.ExecuteAsync(ct => UpdateInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result<Guid>> UpdateInTransactionAsync(
        UpdateAdjustmentDraftCommand command,
        CancellationToken cancellationToken)
    {
        if (!await AdjustmentWriteAuthorization.HasEditAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments.SingleOrDefaultAsync(
            item => item.Id == command.AdjustmentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.AdjustmentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.AdjustmentId));
        }

        if (document.DocumentStatus != DocumentStatus.Draft || document.ReversalOfDocumentId is not null)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotEditable(document.Id, document.DocumentStatus));
        }

        if (document.RowVersion != command.RowVersion)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.RowVersionMismatch(
                document.Id, command.RowVersion, document.RowVersion));
        }

        (List<AdjustmentLine> details, Dictionary<Guid, DocumentLine> lines) = await LoadLinesAsync(
            document.Id, cancellationToken);
        var existing = new Dictionary<Guid, (DocumentLine Line, AdjustmentLine Detail)>();
        foreach (AdjustmentLine detail in details)
        {
            if (!lines.TryGetValue(detail.Id, out DocumentLine? line))
            {
                return Result.Failure<Guid>(AdjustmentLineErrors.NotFound(detail.Id));
            }

            existing[detail.Id] = (line, detail);
        }

        // Pure comparisons first: decide whether any line mutation is really needed before
        // touching the guard, so re-submitting an untouched draft (common on full-draft PUTs)
        // never rejects count-linked or disposal drafts.
        var updates = new List<UpdateRequest>();
        var additions = new List<AdjustmentDraftLine>();
        var removals = new List<Guid>();
        var presentedLineIds = new HashSet<Guid>();
        var addMaterials = new HashSet<Guid>();
        foreach (AdjustmentDraftLine request in command.Lines)
        {
            if (request.AdjustmentLineId is Guid lineId)
            {
                if (!presentedLineIds.Add(lineId))
                {
                    return Result.Failure<Guid>(AdjustmentLineErrors.Duplicate(document.Id, request.MaterialId));
                }

                if (!existing.TryGetValue(lineId, out (DocumentLine Line, AdjustmentLine Detail) matched) ||
                    matched.Line.MaterialId != request.MaterialId)
                {
                    return Result.Failure<Guid>(AdjustmentLineErrors.NotFound(lineId));
                }

                if (matched.Line.Quantity != Math.Abs(request.QuantityDelta) || matched.Detail.Reason != request.Reason)
                {
                    updates.Add(new UpdateRequest(matched.Line, matched.Detail, request));
                }
            }
            else
            {
                if (!addMaterials.Add(request.MaterialId))
                {
                    return Result.Failure<Guid>(AdjustmentLineErrors.Duplicate(document.Id, request.MaterialId));
                }

                additions.Add(request);
            }
        }

        foreach (Guid lineId in existing.Keys.Where(lineId => !presentedLineIds.Contains(lineId)))
        {
            removals.Add(lineId);
        }

        if (updates.Count > 0 || removals.Count > 0 || additions.Count > 0)
        {
            await warehouseOperationLock.AcquireAsync([document.WarehouseId], cancellationToken);
            Result guard = await AdjustmentLineMutationGuard.ValidateAsync(
                context, document, command.RowVersion, cancellationToken);
            if (guard.IsFailure)
            {
                return Result.Failure<Guid>(guard.Error);
            }
        }

        foreach (UpdateRequest update in updates)
        {
            Result updateResult = await UpdateLineAsync(document, update, cancellationToken);
            if (updateResult.IsFailure)
            {
                return Result.Failure<Guid>(updateResult.Error);
            }
        }

        foreach (AdjustmentLine detail in details.Where(detail => removals.Contains(detail.Id)))
        {
            DocumentLine line = lines[detail.Id];
            detail.MarkAsRemoved();
            line.MarkAsRemoved();
            context.AdjustmentLines.Remove(detail);
            context.DocumentLines.Remove(line);
        }

        foreach (AdjustmentDraftLine addition in additions)
        {
            Result addResult = await AddLineAsync(document, addition, cancellationToken);
            if (addResult.IsFailure)
            {
                return Result.Failure<Guid>(addResult.Error);
            }
        }

        if (updates.Count > 0 || removals.Count > 0 || additions.Count > 0)
        {
            Result mutation = document.RegisterDetailMutation();
            if (mutation.IsFailure)
            {
                return Result.Failure<Guid>(mutation.Error);
            }
        }

        if (command.Reason is not null)
        {
            InventoryAdjustment? adjustment = await context.InventoryAdjustments
                .SingleOrDefaultAsync(item => item.Id == document.Id, cancellationToken);
            if (adjustment is null)
            {
                return Result.Failure<Guid>(InventoryAdjustmentErrors.Required(document.Id));
            }

            Result reasonUpdate = adjustment.UpdateReason(command.Reason);
            if (reasonUpdate.IsFailure)
            {
                return Result.Failure<Guid>(reasonUpdate.Error);
            }
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<Guid>(await AdjustmentLineMutationGuard.RowVersionErrorAsync(
                context, document.Id, command.RowVersion, cancellationToken));
        }

        return document.Id;
    }

    private async Task<(List<AdjustmentLine>, Dictionary<Guid, DocumentLine>)> LoadLinesAsync(
        Guid documentId,
        CancellationToken cancellationToken)
    {
        List<AdjustmentLine> details = await context.AdjustmentLines
            .Where(item => item.AdjustmentId == documentId)
            .ToListAsync(cancellationToken);
        Dictionary<Guid, DocumentLine> lines = await context.DocumentLines
            .Where(item => item.DocumentId == documentId)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        return (details, lines);
    }

    private async Task<Result> UpdateLineAsync(
        WarehouseDocument document,
        UpdateRequest update,
        CancellationToken cancellationToken)
    {
        // The draft line has no unit concept, so the payload's quantity delta is a base-unit
        // signed difference; the document line keeps the absolute quantity.
        Result<DocumentLineCatalogContext> catalogResult = await DocumentLineCatalogResolver.ResolveAsync(
            context, update.Request.MaterialId, null, cancellationToken);
        if (catalogResult.IsFailure)
        {
            return Result.Failure(catalogResult.Error);
        }

        DocumentLineCatalogContext catalog = catalogResult.Value;
        Result capabilityResult = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document,
            catalog.MaterialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
        if (capabilityResult.IsFailure)
        {
            return capabilityResult;
        }
        Result<DocumentLineProvenance> provenance = catalog.CaptureProvenance();
        if (provenance.IsFailure)
        {
            return Result.Failure(provenance.Error);
        }

        Result lineUpdate = update.Line.Update(DocumentLineType.Normal, Math.Abs(update.Request.QuantityDelta),
            null, Math.Abs(update.Request.QuantityDelta), null, null, null, null, provenance.Value);
        if (lineUpdate.IsFailure)
        {
            return lineUpdate;
        }

        return update.Detail.Update(update.Request.QuantityDelta, update.Request.Reason);
    }

    private async Task<Result> AddLineAsync(
        WarehouseDocument document,
        AdjustmentDraftLine requestLine,
        CancellationToken cancellationToken)
    {
        if (requestLine.AssetId is not null)
        {
            return Result.Failure(AdjustmentLineErrors.AssetQuantityAdjustmentNotSupported);
        }

        Result<DocumentLineCatalogContext> catalogResult = await DocumentLineCatalogResolver.ResolveAsync(
            context, requestLine.MaterialId, null, cancellationToken);
        if (catalogResult.IsFailure)
        {
            return Result.Failure(catalogResult.Error);
        }

        DocumentLineCatalogContext catalog = catalogResult.Value;
        Result capabilityResult = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, catalog.MaterialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
        if (capabilityResult.IsFailure)
        {
            return capabilityResult;
        }
        if (catalog.Material.IsAssetTracked)
        {
            return Result.Failure(AdjustmentLineErrors.AssetQuantityAdjustmentNotSupported);
        }

        Result<decimal> baseQuantity = BaseQuantityCalculator.Calculate(
            requestLine.MaterialId, Math.Abs(requestLine.QuantityDelta), null,
            catalog.BaseUnitId, catalog.Conversion);
        if (baseQuantity.IsFailure)
        {
            return Result.Failure(baseQuantity.Error);
        }

        var lineId = Guid.NewGuid();
        Result<DocumentLineProvenance> provenance = catalog.CaptureProvenance();
        if (provenance.IsFailure)
        {
            return Result.Failure(provenance.Error);
        }

        Result<DocumentLine> line = DocumentLine.Create(
            lineId, document.Id, requestLine.MaterialId, DocumentLineType.Normal,
            Math.Abs(requestLine.QuantityDelta), null, baseQuantity.Value,
            null, null, null, provenance: provenance.Value);
        Result<AdjustmentLine> adjustmentLine = AdjustmentLine.Create(
            lineId, document.Id, requestLine.QuantityDelta, requestLine.Reason);
        if (line.IsFailure || adjustmentLine.IsFailure)
        {
            return line.IsFailure ? Result.Failure(line.Error) : Result.Failure(adjustmentLine.Error);
        }

        context.DocumentLines.Add(line.Value);
        context.AdjustmentLines.Add(adjustmentLine.Value);
        return Result.Success();
    }

    private sealed record UpdateRequest(DocumentLine Line, AdjustmentLine Detail, AdjustmentDraftLine Request);
}
