using Application.Abstractions.Assets;
using Application.Abstractions.Data;
using Application.Abstractions.Ledger;
using Application.Abstractions.Posting;
using Application.Abstractions.Warehouses;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.WarehouseDocuments;

internal sealed class OpeningPostingStrategy(
    IApplicationDbContext dbContext,
    ICapabilityCheckService capabilityCheckService,
    IInventoryKeyLock inventoryKeyLock,
    IReceivedAssetFactory receivedAssetFactory) : IDocumentPostingStrategy
{
    public DocumentType DocumentType => DocumentType.Opening;

    public async Task<Result<PostingPlan>> PrepareAsync(
        DocumentPostingContext context,
        CancellationToken cancellationToken)
    {
        // PRD §6.6: every Initial line must carry a strictly positive base quantity.
        DocumentLine? nonPositiveLine = context.Lines.FirstOrDefault(line => line.BaseQuantity <= 0);

        if (nonPositiveLine is not null)
        {
            return Result.Failure<PostingPlan>(
                OpeningDocumentErrors.OpeningQuantityMustBePositive(
                    context.Document.Id,
                    nonPositiveLine.Id,
                    nonPositiveLine.BaseQuantity));
        }

        // CONFLICT-104 / PRD §6.3: OpeningType.Correction is superseded. Only Initial survives.
        DocumentLine? correctionLine = context.Lines
            .FirstOrDefault(line => line.OpeningType == OpeningType.Correction);

        if (correctionLine is not null)
        {
            return Result.Failure<PostingPlan>(OpeningDocumentErrors.CorrectionRequiresAdjustment(
                context.Document.Id,
                correctionLine.Id));
        }

        DocumentLine? missingTypeLine = context.Lines.FirstOrDefault(line => line.OpeningType is null);

        if (missingTypeLine is not null)
        {
            return Result.Failure<PostingPlan>(
                DocumentLineErrors.OpeningTypeRequired(context.Document.Id));
        }

        Guid? duplicateMaterialId = context.Lines
            .GroupBy(line => line.MaterialId)
            .Where(group => group.Count() > 1)
            .Select(group => (Guid?)group.Key)
            .FirstOrDefault();

        if (duplicateMaterialId is not null)
        {
            return Result.Failure<PostingPlan>(OpeningDocumentErrors.DuplicateMaterial(
                context.Document.Id,
                duplicateMaterialId.Value));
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

        // PRD §6.7 / D-OPEN-02: Opening is a distinct warehouse capability. Verify each
        // material\'s domain has been granted the Opening operation for this warehouse.
        Guid[] materialDomainIds = catalogResult.Value.Values
            .Select(item => item.MaterialDomainId)
            .Distinct()
            .ToArray();

        Result capabilityResult = await capabilityCheckService.EnsureAllowedBatchAsync(
            context.Document.WarehouseId,
            materialDomainIds,
            OperationType.Opening,
            cancellationToken);

        if (capabilityResult.IsFailure)
        {
            PostingMaterialInfo firstMaterial = catalogResult.Value.Values.First();
            return Result.Failure<PostingPlan>(
                OpeningDocumentErrors.OpeningCapabilityNotGranted(
                    context.Document.WarehouseId,
                    firstMaterial.Material.Id));
        }

        // Serializes concurrent posting for the same (warehouse, material) keys so the
        // per-material uniqueness check below is decisive.
        (Guid WarehouseId, Guid MaterialId)[] keys = context.Lines
            .Select(line => (context.Document.WarehouseId, line.MaterialId))
            .ToArray();

        await inventoryKeyLock.AcquireAsync(keys, cancellationToken);

        // PRD §6.2 / D-OPEN-02: warehouse-level one-time initialization state.
        // BE-INF-BUG-003: load any existing state row, whatever its disposition. Filtering
        // to Initialized let a Reversed row (and its unique warehouse_id index) slip through
        // Prepare and explode as a raw DbUpdateException at SaveChanges. Every existing row
        // blocks a new Opening before any new state row is written: Initialized (real or
        // zero-stock) keeps the existing WarehouseAlreadyInitialized rejection, and Reversed
        // is rejected the same way (re-initialization is not permitted, PRD §6.2).
        WarehouseInitializationState? existingState = await dbContext.WarehouseInitializationStates
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.WarehouseId == context.Document.WarehouseId,
                cancellationToken);

        if (existingState is not null)
        {
            return Result.Failure<PostingPlan>(
                OpeningDocumentErrors.WarehouseAlreadyInitialized(
                    context.Document.WarehouseId,
                    existingState.AsOfDate,
                    existingState.IsZeroStock));
        }

        // PRD §6.2: per-(warehouse, material) one-time guard. The DB partial unique index
        // ix_stock_movements_initial_opening_once is the final defense.
        Guid[] materialIds = context.Lines.Select(line => line.MaterialId).ToArray();
        Guid? initializedMaterialId = await dbContext.StockMovements
            .Where(movement =>
                movement.WarehouseId == context.Document.WarehouseId &&
                materialIds.Contains(movement.MaterialId))
            .Select(movement => (Guid?)movement.MaterialId)
            .FirstOrDefaultAsync(cancellationToken);

        if (initializedMaterialId is not null)
        {
            return Result.Failure<PostingPlan>(OpeningDocumentErrors.AlreadyInitialized(
                context.Document.WarehouseId,
                initializedMaterialId.Value));
        }

        var movements = context.Lines
            .Select(line => new MovementDraft(
                context.Document.WarehouseId,
                line.MaterialId,
                context.Document.Id,
                line.Id,
                MovementType.Opening,
                line.BaseQuantity))
            .ToList();

        return new PostingPlan(movements);
    }

    public Task<Result> ApplySideEffectsAsync(
        DocumentPostingContext context,
        PostingPlan plan,
        CancellationToken cancellationToken)
    {
        // PRD §6.9 / D-OPEN-02: assets created at initialization get the canonical
        // OpeningRegistered event, NOT the Receiving-only Received event. The
        // v_asset_current_status derivation consults OpeningRegistered to compute
        // InStock for assets introduced by Opening Balance.
        foreach (DocumentLine line in context.Lines)
        {
            Result<IReadOnlyList<Asset>> assetsResult = receivedAssetFactory.CreateForLine(
                line,
                context.Document.WarehouseId,
                context.PostedAtUtc,
                CapturedAssetIdentityLookup.For(context, line.Id));

            if (assetsResult.IsFailure)
            {
                return Task.FromResult(Result.Failure(assetsResult.Error));
            }

            dbContext.Assets.AddRange(assetsResult.Value);

            foreach (Asset asset in assetsResult.Value)
            {
                Result<AssetMovementHistory> historyResult = AssetMovementHistory.Create(
                    Guid.NewGuid(),
                    asset.Id,
                    context.Document.Id,
                    AssetMovementType.OpeningRegistered,
                    context.PostedAtUtc);

                if (historyResult.IsFailure)
                {
                    return Task.FromResult(Result.Failure(historyResult.Error));
                }

                dbContext.AssetMovementHistories.Add(historyResult.Value);
            }
        }

        // PRD §6.2 / §6.10 / D-OPEN-02: persist the explicit warehouse-level initialization
        // state row. The unique index ix_warehouse_initialization_states_warehouse_id is
        // the final defense against a duplicate initial initialization under retries.
        DateOnly asOfDate = context.Document.OpeningAsOfDate
            ?? throw new InvalidOperationException(
                $"Opening document \'{context.Document.Id}\' reached the posting pipeline without an as-of date; " +
                "WarehouseDocument.ValidateForPosting should have rejected it.");

        var state = WarehouseInitializationState.RecordInitial(
            context.Document.WarehouseId,
            context.Document.Id,
            asOfDate,
            isZeroStock: context.Lines.Count == 0,
            context.PostedAtUtc,
            context.PostedBy);

        dbContext.WarehouseInitializationStates.Add(state);

        return Task.FromResult(Result.Success());
    }
}
