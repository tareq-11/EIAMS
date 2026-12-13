using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Warehouses;
using Application.WarehouseDocuments;
using Application.Warehouses;
using Application.DocumentLines;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryAdjustments.UpdateLine;

internal sealed class UpdateAdjustmentLineCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    ICapabilityCheckService capabilityCheckService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<UpdateAdjustmentLineCommand>
{
    public Task<Result> Handle(UpdateAdjustmentLineCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => UpdateInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> UpdateInTransactionAsync(UpdateAdjustmentLineCommand command, CancellationToken cancellationToken)
    {
        if (!await AdjustmentWriteAuthorization.HasEditAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken))
        {
            return Result.Failure(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments.SingleOrDefaultAsync(
            item => item.Id == command.DocumentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        // Same manager-only gate as the create/update-draft paths (D-ADJ-01).
        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        await warehouseOperationLock.AcquireAsync([document.WarehouseId], cancellationToken);

        Result guard = await AdjustmentLineMutationGuard.ValidateAsync(
            context, document, command.ExpectedRowVersion, cancellationToken);
        if (guard.IsFailure)
        {
            return guard;
        }

        DocumentLine? line = await context.DocumentLines.SingleOrDefaultAsync(
            item => item.Id == command.LineId && item.DocumentId == document.Id, cancellationToken);
        AdjustmentLine? adjustmentLine = await context.AdjustmentLines.SingleOrDefaultAsync(
            item => item.Id == command.LineId && item.AdjustmentId == document.Id, cancellationToken);
        if (line is null || adjustmentLine is null)
        {
            return Result.Failure(AdjustmentLineErrors.NotFound(command.LineId));
        }

        Result<DocumentLineCatalogContext> catalogResult = await DocumentLineCatalogResolver.ResolveAsync(
            context, line.MaterialId, command.UnitId, cancellationToken);
        if (catalogResult.IsFailure)
        {
            return Result.Failure(catalogResult.Error);
        }

        Result capabilityResult = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, catalogResult.Value.MaterialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
        if (capabilityResult.IsFailure)
        {
            return capabilityResult;
        }

        Result<decimal> baseQuantity = BaseQuantityCalculator.Calculate(
            line.MaterialId, Math.Abs(command.Difference), command.UnitId,
            catalogResult.Value.BaseUnitId, catalogResult.Value.Conversion);
        if (baseQuantity.IsFailure)
        {
            return Result.Failure(baseQuantity.Error);
        }

        decimal signedBaseDifference = Math.Sign(command.Difference) * baseQuantity.Value;
        Result<DocumentLineProvenance> provenance = catalogResult.Value.CaptureProvenance();
        if (provenance.IsFailure)
        {
            return Result.Failure(provenance.Error);
        }

        Result lineUpdate = line.Update(DocumentLineType.Normal, Math.Abs(command.Difference),
            command.UnitId, baseQuantity.Value, null, null, null, null,
            provenance.Value);
        Result detailUpdate = adjustmentLine.Update(signedBaseDifference, command.Reason);
        if (lineUpdate.IsFailure || detailUpdate.IsFailure)
        {
            return lineUpdate.IsFailure ? lineUpdate : detailUpdate;
        }

        Result mutation = document.RegisterDetailMutation();
        if (mutation.IsFailure)
        {
            return mutation;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(await AdjustmentLineMutationGuard.RowVersionErrorAsync(
                context, document.Id, command.ExpectedRowVersion, cancellationToken));
        }

        return Result.Success();
    }
}
