using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Recipients;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseDocuments.GetById;

internal sealed class GetWarehouseDocumentByIdQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    ICounterpartResolver counterpartResolver)
    : IQueryHandler<GetWarehouseDocumentByIdQuery, WarehouseDocumentDetailsResponse>
{
    public async Task<Result<WarehouseDocumentDetailsResponse>> Handle(
        GetWarehouseDocumentByIdQuery query,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken))
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocumentDetailsResponse? document = await (
            from d in context.WarehouseDocuments.AsNoTracking()
            join w in context.Warehouses.AsNoTracking() on d.WarehouseId equals w.Id
            where d.Id == query.DocumentId
            select new WarehouseDocumentDetailsResponse
            {
                Id = d.Id,
                WarehouseId = d.WarehouseId,
                WarehouseCode = w.Code,
                WarehouseName = w.Name,
                CreatedAtUtc = d.CreatedAtUtc,
                CreatedBy = d.CreatedBy,
                DocumentType = d.DocumentType.ToString(),
                PaperDocumentNumber = d.PaperDocumentNumber,
                PaperDocumentYear = d.PaperDocumentYear,
                SystemReferenceNumber = d.SystemReferenceNumber,
                SignedCopyAttachmentId = d.SignedCopyAttachmentId,
                DocumentStatus = d.DocumentStatus.ToString(),
                PostedBy = d.PostedBy,
                PostedAtUtc = d.PostedAtUtc,
                ReversalOfDocumentId = d.ReversalOfDocumentId,
                RowVersion = d.RowVersion,
                OpeningAsOfDate = d.OpeningAsOfDate,
                OpeningIsZeroStock = d.OpeningIsZeroStock
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (document is null)
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        document.ReversedByDocumentId = await context.WarehouseDocuments
            .AsNoTracking()
            .Where(d => d.ReversalOfDocumentId == query.DocumentId)
            .Select(d => (Guid?)d.Id)
            .SingleOrDefaultAsync(cancellationToken);

        switch (document.DocumentType)
        {
            case "Receiving":
                document.ReceivingInfo = await context.ReceivingInfos
                    .AsNoTracking()
                    .Where(info => info.Id == query.DocumentId)
                    .Select(info => new ReceivingInfoResponse
                    {
                        SupplierRef = info.SupplierRef,
                        SupplierInvoiceRef = info.SupplierInvoiceRef,
                        ReceivingType = info.ReceivingType.ToString()
                    })
                    .SingleOrDefaultAsync(cancellationToken);
                break;
            case "Issue":
                document.IssueTo = await context.IssueTos
                    .AsNoTracking()
                    .Where(info => info.Id == query.DocumentId)
                    .Select(info => new IssueToResponse
                    {
                        RecipientType = info.RecipientType.ToString(),
                        RecipientId = info.RecipientId,
                        IssueReason = info.IssueReason
                    })
                    .SingleOrDefaultAsync(cancellationToken);

                if (document.IssueTo is not null &&
                    Enum.TryParse(document.IssueTo.RecipientType, out PartyType issueRecipientType))
                {
                    CounterpartResolution? recipient = await counterpartResolver.ResolveAsync(
                        issueRecipientType,
                        document.IssueTo.RecipientId,
                        cancellationToken);
                    document.IssueTo.RecipientDisplayName = recipient?.DisplayName;
                    document.IssueTo.RecipientStatus = recipient?.Status.ToString();
                }
                break;
            case "Transfer":
                document.TransferInfo = await context.TransferInfos
                    .AsNoTracking()
                    .Where(info => info.Id == query.DocumentId)
                    .Select(info => new TransferInfoResponse
                    {
                        DestinationWarehouseId = info.DestinationWarehouseId,
                        TransferReason = info.TransferReason
                    })
                    .SingleOrDefaultAsync(cancellationToken);
                break;
            case "Return":
                document.ReturnInfo = await context.ReturnInfos
                    .AsNoTracking()
                    .Where(info => info.Id == query.DocumentId)
                    .Select(info => new ReturnInfoResponse
                    {
                        OriginalIssueDocumentId = info.OriginalIssueDocumentId,
                        ReturnReason = info.ReturnReason
                    })
                    .SingleOrDefaultAsync(cancellationToken);

                if (document.ReturnInfo is not null)
                {
                    var originalRecipient = await context.IssueTos
                        .AsNoTracking()
                        .Where(info => info.Id == document.ReturnInfo.OriginalIssueDocumentId)
                        .Select(info => new { info.RecipientType, info.RecipientId })
                        .SingleOrDefaultAsync(cancellationToken);

                    if (originalRecipient is not null)
                    {
                        CounterpartResolution? recipient = await counterpartResolver.ResolveAsync(
                            originalRecipient.RecipientType,
                            originalRecipient.RecipientId,
                            cancellationToken);
                        document.ReturnInfo.OriginalRecipientType = originalRecipient.RecipientType.ToString();
                        document.ReturnInfo.OriginalRecipientId = originalRecipient.RecipientId;
                        document.ReturnInfo.OriginalRecipientDisplayName = recipient?.DisplayName;
                        document.ReturnInfo.OriginalRecipientStatus = recipient?.Status.ToString();
                    }
                }
                break;
            case "Adjustment":
                document.InventoryAdjustment = await context.InventoryAdjustments
                    .AsNoTracking()
                    .Where(info => info.Id == query.DocumentId)
                    .Select(info => new InventoryAdjustmentResponse
                    {
                        CountId = info.CountId,
                        AdjustmentKind = info.AdjustmentKind.ToString(),
                        Status = info.Status.ToString(),
                        Reason = info.Reason
                    })
                    .SingleOrDefaultAsync(cancellationToken);
                break;
        }

        document.Lines = await (
                from l in context.DocumentLines.AsNoTracking()
                join m in context.Materials.AsNoTracking() on l.MaterialId equals m.Id
                join u in context.UnitsOfMeasure.AsNoTracking() on l.UnitId equals u.Id into units
                from u in units.DefaultIfEmpty()
                where l.DocumentId == query.DocumentId
                orderby l.CreatedAtUtc, l.Id
                select new DocumentLineResponse
                {
                    Id = l.Id,
                    SourceLineId = l.SourceLineId,
                    MaterialId = l.MaterialId,
                    MaterialCode = m.Code,
                    MaterialNameAr = m.NameAr,
                    UnitSymbol = u == null ? null : u.Symbol,
                    LineType = l.LineType.ToString(),
                    Quantity = l.Quantity,
                    UnitId = l.UnitId,
                    BaseQuantity = l.BaseQuantity,
                    UnitPrice = l.UnitPrice,
                    BatchNumber = l.BatchNumber,
                    ExpiryDate = l.ExpiryDate,
                    OpeningType = l.OpeningType == null ? null : l.OpeningType.ToString()
                })
            .ToListAsync(cancellationToken);

        Guid[] lineIds = document.Lines.Select(line => line.Id).ToArray();

        if (document.DocumentType == "Adjustment" && lineIds.Length > 0)
        {
            Dictionary<Guid, AdjustmentLineResponse> adjustmentsByLineId = await context.AdjustmentLines
                .AsNoTracking()
                .Where(item => lineIds.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, item => new AdjustmentLineResponse
                {
                    Difference = item.Difference,
                    Reason = item.Reason
                }, cancellationToken);

            foreach (DocumentLineResponse line in document.Lines)
            {
                if (adjustmentsByLineId.TryGetValue(line.Id, out AdjustmentLineResponse? adjustment))
                {
                    line.Adjustment = adjustment;
                }
            }
        }

        var assets = await context.Assets
            .AsNoTracking()
            .Where(asset => asset.ReceiptLineId != null && lineIds.Contains(asset.ReceiptLineId.Value))
            .Select(asset => new
            {
                LineId = asset.ReceiptLineId!.Value,
                Asset = new DocumentLineAssetResponse
                {
                    Id = asset.Id,
                    WarehouseId = asset.WarehouseId,
                    AssetNumber = asset.AssetNumber,
                    SerialNumber = asset.SerialNumber,
                    AcquisitionDate = asset.AcquisitionDate,
                    WarrantyExpiry = asset.WarrantyExpiry
                }
            })
            .ToListAsync(cancellationToken);

        // Receipt lines are historical facts, so keep the linked asset's identity and
        // acquisition details. Its current warehouse is a separate, scope-protected fact.
        foreach (var warehouseAssets in assets
                     .GroupBy(item => item.Asset.WarehouseId)
                     .Where(group => group.Key.HasValue))
        {
            if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                    userContext.UserId, warehouseAssets.Key!.Value, cancellationToken))
            {
                foreach (DocumentLineAssetResponse asset in warehouseAssets.Select(item => item.Asset))
                {
                    asset.WarehouseId = null;
                }
            }
        }

        var assetsByLineId = assets
            .GroupBy(item => item.LineId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Asset).ToList());

        foreach (DocumentLineResponse line in document.Lines)
        {
            if (assetsByLineId.TryGetValue(line.Id, out List<DocumentLineAssetResponse>? lineAssets))
            {
                line.Assets = lineAssets;
            }
        }

        var selectedAssets = await (
                from selection in context.DocumentLineAssetSelections.AsNoTracking()
                join asset in context.Assets.AsNoTracking() on selection.AssetId equals asset.Id
                where selection.DocumentId == query.DocumentId
                select new
                {
                    selection.DocumentLineId,
                    Selection = new DocumentLineSelectedAssetResponse
                    {
                        SelectionId = selection.Id,
                        AssetId = asset.Id,
                        AssetNumber = asset.AssetNumber,
                        SerialNumber = asset.SerialNumber
                    }
                })
            .ToListAsync(cancellationToken);

        var selectedAssetsByLineId = selectedAssets
            .GroupBy(item => item.DocumentLineId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Selection).ToList());

        foreach (DocumentLineResponse line in document.Lines)
        {
            if (selectedAssetsByLineId.TryGetValue(
                    line.Id,
                    out List<DocumentLineSelectedAssetResponse>? lineSelections))
            {
                line.SelectedAssets = lineSelections;
            }
        }

        document.Attachments = await context.DocumentAttachments
            .AsNoTracking()
            .Where(a => a.DocumentId == query.DocumentId)
            .Select(a => new DocumentAttachmentResponse
            {
                Id = a.Id,
                AttachmentType = a.AttachmentType.ToString(),
                OriginalFilename = a.OriginalFilename,
                MimeType = a.MimeType,
                FileSize = a.FileSize,
                UploadedAtUtc = a.UploadedAtUtc
            })
            .ToListAsync(cancellationToken);

        return document;
    }
}
