using Application.Abstractions.Data;
using Application.Abstractions.Ledger;
using Application.Abstractions.Policies;
using Application.Abstractions.Posting;
using Application.Abstractions.Warehouses;
using Application.Warehouses;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.TransferInfos;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Assets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

internal sealed class TransferPostingStrategy(
    IApplicationDbContext dbContext,
    ICapabilityCheckService capabilityCheckService,
    ITransferPolicyService transferPolicyService,
    AssetPostingSelectionService assetPostingSelectionService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions) : IDocumentPostingStrategy
{
    private TransferInfo? preparedTransferInfo;

    public DocumentType DocumentType => DocumentType.Transfer;

    public async Task<Result<PostingPlan>> PrepareAsync(
        DocumentPostingContext context,
        CancellationToken cancellationToken)
    {
        if (context.Lines.Count == 0)
        {
            return Result.Failure<PostingPlan>(WarehouseDocumentErrors.LinesRequired(context.Document.Id));
        }

        TransferInfo? transferInfo = await dbContext.TransferInfos
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == context.Document.Id, cancellationToken);

        if (transferInfo is null)
        {
            return Result.Failure<PostingPlan>(TransferInfoErrors.Required(context.Document.Id));
        }

        preparedTransferInfo = transferInfo;

        Result destinationResult = await ValidateDestinationAsync(context, transferInfo, cancellationToken);

        if (destinationResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(destinationResult.Error);
        }

        if (context.Document.ReversalOfDocumentId is null)
        {
            Result policyResult = await transferPolicyService.EnsureTransferAllowedAsync(
                context.Document.WarehouseId,
                transferInfo.DestinationWarehouseId,
                cancellationToken);

            if (policyResult.IsFailure)
            {
                return Result.Failure<PostingPlan>(policyResult.Error);
            }
        }

        Result<IReadOnlyDictionary<Guid, PostingMaterialInfo>> catalogResult =
            await PostingMaterialCatalogLoader.LoadAsync(
                dbContext,
                context.Document.Id,
                context.Lines,
                cancellationToken);

        if (catalogResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(catalogResult.Error);
        }

        Guid[] materialDomainIds = catalogResult.Value.Values
            .Select(item => item.MaterialDomainId)
            .Distinct()
            .ToArray();

        // Per the transfer policy (decision C1), the SOURCE warehouse must be able to both Transfer
        // the material out and Receive it: TransferOut is treated as the source's counterpart of a
        // Receiving capability for the material's domain. The destination keeps its Transfer check.
        Result sourceCapabilityResult = await capabilityCheckService.EnsureAllowedBatchAsync(
            context.Document.WarehouseId,
            materialDomainIds,
            OperationType.Transfer,
            cancellationToken);

        if (sourceCapabilityResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(sourceCapabilityResult.Error);
        }

        Result sourceReceivingCapabilityResult = await capabilityCheckService.EnsureAllowedBatchAsync(
            context.Document.WarehouseId,
            materialDomainIds,
            OperationType.Receiving,
            cancellationToken);

        if (sourceReceivingCapabilityResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(sourceReceivingCapabilityResult.Error);
        }

        Result destinationCapabilityResult = await capabilityCheckService.EnsureAllowedBatchAsync(
            transferInfo.DestinationWarehouseId,
            materialDomainIds,
            OperationType.Transfer,
            cancellationToken);

        if (destinationCapabilityResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(destinationCapabilityResult.Error);
        }

        // G-2: an Asset line moves the EXISTING asset row to the destination. The selection is
        // validated and the per-asset key lock is taken here, in the same position the Issue and
        // Opening strategies take it (after the warehouse/material locks, inside PrepareAsync).
        Result<IReadOnlyList<Asset>> assetSelectionsResult =
            await assetPostingSelectionService.LockAndValidateForTransferAsync(
                context.Document,
                context.Lines,
                cancellationToken);

        if (assetSelectionsResult.IsFailure)
        {
            return Result.Failure<PostingPlan>(assetSelectionsResult.Error);
        }

        var movements = new List<MovementDraft>(context.Lines.Count * 2);

        foreach (DocumentLine line in context.Lines)
        {
            movements.Add(new MovementDraft(
                context.Document.WarehouseId,
                line.MaterialId,
                context.Document.Id,
                line.Id,
                MovementType.TransferOut,
                -line.BaseQuantity));
            movements.Add(new MovementDraft(
                transferInfo.DestinationWarehouseId,
                line.MaterialId,
                context.Document.Id,
                line.Id,
                MovementType.TransferIn,
                line.BaseQuantity));
        }

        return new PostingPlan(movements);
    }

    public async Task<Result> ApplySideEffectsAsync(
        DocumentPostingContext context,
        PostingPlan plan,
        CancellationToken cancellationToken)
    {
        TransferInfo? transferInfo = preparedTransferInfo ?? await dbContext.TransferInfos
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == context.Document.Id, cancellationToken);

        if (transferInfo is null)
        {
            return Result.Failure(TransferInfoErrors.Required(context.Document.Id));
        }

        // Asset lines: relocate each selected asset row to the destination warehouse and record the
        // Transferred movement. The asset identity (Id/AssetNumber/SerialNumber/ReceiptLineId) is
        // preserved - the row is moved, never replaced.
        foreach (Asset asset in assetPostingSelectionService.GetPreparedTransferSelections(context.Document.Id))
        {
            Result moveResult = asset.MoveToWarehouse(transferInfo.DestinationWarehouseId);

            if (moveResult.IsFailure)
            {
                return moveResult;
            }

            Result<AssetMovementHistory> historyResult = AssetMovementHistory.Create(
                Guid.NewGuid(),
                asset.Id,
                context.Document.Id,
                AssetMovementType.Transferred,
                context.PostedAtUtc);

            if (historyResult.IsFailure)
            {
                return historyResult;
            }

            dbContext.AssetMovementHistories.Add(historyResult.Value);
        }

        return Result.Success();
    }

    private async Task<Result> ValidateDestinationAsync(
        DocumentPostingContext context,
        TransferInfo transferInfo,
        CancellationToken cancellationToken)
    {
        if (transferInfo.DestinationWarehouseId == context.Document.WarehouseId)
        {
            return Result.Failure(TransferInfoErrors.DestinationSameAsSource(
                context.Document.Id,
                context.Document.WarehouseId));
        }

        Warehouse? destination = await dbContext.Warehouses
            .AsNoTracking()
            .SingleOrDefaultAsync(warehouse => warehouse.Id == transferInfo.DestinationWarehouseId, cancellationToken);

        if (destination is null)
        {
            return Result.Failure(WarehouseErrors.NotFound(transferInfo.DestinationWarehouseId));
        }

        if (destination.Status != Status.Active)
        {
            return Result.Failure(WarehouseErrors.Inactive(destination.Id));
        }

        return migrationOptions.Value.UseOperationCapabilities || destination.CanHoldStock
            ? Result.Success()
            : Result.Failure(WarehouseErrors.CannotHoldStock(destination.Id));
    }
}
