using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryAdjustments.GetById;

internal sealed class GetInventoryAdjustmentByIdQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryAdjustmentByIdQuery, InventoryAdjustmentDetailsResponse>
{
    public async Task<Result<InventoryAdjustmentDetailsResponse>> Handle(
        GetInventoryAdjustmentByIdQuery query,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken))
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                WarehouseDocumentErrors.Forbidden);
        }

        var header = await (
                from adjustment in context.InventoryAdjustments.AsNoTracking()
                join document in context.WarehouseDocuments.AsNoTracking() on adjustment.Id equals document.Id
                join warehouse in context.Warehouses.AsNoTracking() on document.WarehouseId equals warehouse.Id
                where adjustment.Id == query.AdjustmentId
                select new { Adjustment = adjustment, Document = document, Warehouse = warehouse })
            .SingleOrDefaultAsync(cancellationToken);
        if (header is null)
        {
            // A reversal carries no inventory_adjustments row of its own: it is surfaced
            // from the document that reverses the adjustment.
            return await GetReversalAsync(query.AdjustmentId, cancellationToken);
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, header.Document.WarehouseId, cancellationToken))
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                InventoryAdjustmentErrors.NotFound(query.AdjustmentId));
        }

        List<InventoryAdjustmentLineResponse> lines = await (
                from detail in context.AdjustmentLines.AsNoTracking()
                join line in context.DocumentLines.AsNoTracking() on detail.Id equals line.Id
                join material in context.Materials.AsNoTracking() on line.MaterialId equals material.Id
                where detail.AdjustmentId == query.AdjustmentId
                orderby material.Code, line.Id
                select new InventoryAdjustmentLineResponse(
                    line.Id,
                    material.Id,
                    material.Code,
                    material.NameAr,
                    line.Quantity,
                    detail.Difference,
                    detail.Reason,
                    (from selection in context.DocumentLineAssetSelections.AsNoTracking()
                     join asset in context.Assets.AsNoTracking() on selection.AssetId equals asset.Id
                     where selection.DocumentId == query.AdjustmentId && selection.DocumentLineId == line.Id
                     orderby asset.AssetNumber
                     select new AdjustmentAssetResponse(asset.Id, asset.AssetNumber, asset.SerialNumber)).ToList()))
            .ToListAsync(cancellationToken);

        return new InventoryAdjustmentDetailsResponse(
            header.Adjustment.Id,
            header.Document.WarehouseId,
            header.Warehouse.Code,
            header.Warehouse.Name,
            header.Adjustment.CountId,
            header.Adjustment.AdjustmentKind.ToString(),
            header.Adjustment.Status.ToString(),
            header.Adjustment.Reason,
            header.Document.SystemReferenceNumber,
            header.Document.DocumentStatus.ToString(),
            header.Adjustment.CreatedAtUtc,
            header.Document.PostedAtUtc,
            header.Document.RowVersion,
            lines);
    }

    /// <summary>
    /// Projects a reversal document through the same response shape as the adjustment it
    /// compensates: the purpose and the count come from the source adjustment, everything
    /// else from the reversal document itself. A reversal is unknown to the adjustments read
    /// model, so an unknown id and an out-of-scope caller both answer NotFound.
    /// </summary>
    private async Task<Result<InventoryAdjustmentDetailsResponse>> GetReversalAsync(
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var reversal = await (
                from document in context.WarehouseDocuments.AsNoTracking()
                join warehouse in context.Warehouses.AsNoTracking() on document.WarehouseId equals warehouse.Id
                where document.Id == documentId && document.ReversalOfDocumentId != null
                select new { Document = document, Warehouse = warehouse, SourceDocumentId = document.ReversalOfDocumentId })
            .SingleOrDefaultAsync(cancellationToken);
        if (reversal is null)
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                InventoryAdjustmentErrors.NotFound(documentId));
        }

        Guid? reversalSourceId = reversal.SourceDocumentId;
        if (reversalSourceId is null)
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                InventoryAdjustmentErrors.NotFound(documentId));
        }

        Guid sourceDocumentId = reversalSourceId.Value;

        // The scope check comes before the source lookup: an out-of-scope caller must not be
        // able to tell an existing reversal from a missing one.
        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, reversal.Document.WarehouseId, cancellationToken))
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                InventoryAdjustmentErrors.NotFound(documentId));
        }

        InventoryAdjustment? source = await context.InventoryAdjustments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == sourceDocumentId, cancellationToken);
        if (source is null)
        {
            return Result.Failure<InventoryAdjustmentDetailsResponse>(
                InventoryAdjustmentErrors.NotFound(documentId));
        }

        // The reversal reason lives on the lifecycle evidence: the document only carries it
        // transiently, until the interceptor writes the "Created" event.
        string? reason = await context.DocumentLifecycleEvents.AsNoTracking()
            .Where(item => item.DocumentId == documentId && item.Reason != null && item.Reason != string.Empty)
            .OrderByDescending(item => item.ResultingRowVersion)
            .ThenByDescending(item => item.OccurredAtUtc)
            .Select(item => item.Reason)
            .FirstOrDefaultAsync(cancellationToken);

        var sourceLines = await (
                from detail in context.AdjustmentLines.AsNoTracking()
                join sourceLine in context.DocumentLines.AsNoTracking() on detail.Id equals sourceLine.Id
                where detail.AdjustmentId == sourceDocumentId
                select new { sourceLine.MaterialId, detail.Difference, detail.Reason })
            .ToListAsync(cancellationToken);
        var sourceDetails = new Dictionary<Guid, (decimal Difference, string Reason)>();
        foreach (var sourceLine in sourceLines)
        {
            sourceDetails.TryAdd(sourceLine.MaterialId, (sourceLine.Difference, sourceLine.Reason));
        }

        List<InventoryAdjustmentLineResponse> lines = await (
                from line in context.DocumentLines.AsNoTracking()
                join material in context.Materials.AsNoTracking() on line.MaterialId equals material.Id
                where line.DocumentId == documentId
                orderby material.Code, line.Id
                select new InventoryAdjustmentLineResponse(
                    line.Id,
                    material.Id,
                    material.Code,
                    material.NameAr,
                    line.Quantity,
                    0m,
                    string.Empty,
                    (from selection in context.DocumentLineAssetSelections.AsNoTracking()
                     join asset in context.Assets.AsNoTracking() on selection.AssetId equals asset.Id
                     where selection.DocumentId == documentId && selection.DocumentLineId == line.Id
                     orderby asset.AssetNumber
                     select new AdjustmentAssetResponse(asset.Id, asset.AssetNumber, asset.SerialNumber)).ToList()))
            .ToListAsync(cancellationToken);

        var projectedLines = lines
            .Select(line => sourceDetails.TryGetValue(line.MaterialId, out (decimal Difference, string Reason) sourceDetail)
                ? line with { Difference = sourceDetail.Difference, Reason = sourceDetail.Reason }
                : line)
            .ToList();

        string documentStatus = reversal.Document.DocumentStatus.ToString();
        return new InventoryAdjustmentDetailsResponse(
            reversal.Document.Id,
            reversal.Document.WarehouseId,
            reversal.Warehouse.Code,
            reversal.Warehouse.Name,
            source.CountId,
            source.AdjustmentKind.ToString(),
            documentStatus,
            reason ?? string.Empty,
            reversal.Document.SystemReferenceNumber,
            documentStatus,
            reversal.Document.CreatedAtUtc,
            reversal.Document.PostedAtUtc,
            reversal.Document.RowVersion,
            projectedLines);
    }
}
