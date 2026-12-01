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

namespace Application.InventoryAdjustments.AddLine;

internal sealed class AddAdjustmentLineCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    ICapabilityCheckService capabilityCheckService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<AddAdjustmentLineCommand, Guid>
{
    public Task<Result<Guid>> Handle(AddAdjustmentLineCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => AddInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result<Guid>> AddInTransactionAsync(AddAdjustmentLineCommand command, CancellationToken cancellationToken)
    {
        if (!await AdjustmentWriteAuthorization.HasEditAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments.SingleOrDefaultAsync(
            item => item.Id == command.DocumentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        // Same manager-only gate as the create/update-draft paths (D-ADJ-01).
        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        await warehouseOperationLock.AcquireAsync([document.WarehouseId], cancellationToken);

        Result guard = await AdjustmentLineMutationGuard.ValidateAsync(
            context, document, command.ExpectedRowVersion, cancellationToken);
        if (guard.IsFailure)
        {
            return Result.Failure<Guid>(guard.Error);
        }

        bool duplicate = await context.DocumentLines.AsNoTracking().AnyAsync(
            item => item.DocumentId == document.Id && item.MaterialId == command.MaterialId,
            cancellationToken);
        if (duplicate)
        {
            return Result.Failure<Guid>(AdjustmentLineErrors.Duplicate(document.Id, command.MaterialId));
        }

        Result<DocumentLineCatalogContext> catalogResult = await DocumentLineCatalogResolver.ResolveAsync(
            context, command.MaterialId, command.UnitId, cancellationToken);
        if (catalogResult.IsFailure)
        {
            return Result.Failure<Guid>(catalogResult.Error);
        }

        DocumentLineCatalogContext catalog = catalogResult.Value;
        Result capabilityResult = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, catalog.MaterialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
        if (capabilityResult.IsFailure)
        {
            return Result.Failure<Guid>(capabilityResult.Error);
        }
        if (catalog.Material.IsAssetTracked)
        {
            return Result.Failure<Guid>(AdjustmentLineErrors.AssetQuantityAdjustmentNotSupported);
        }

        Result<decimal> baseQuantity = BaseQuantityCalculator.Calculate(
            command.MaterialId, Math.Abs(command.Difference), command.UnitId,
            catalog.BaseUnitId, catalog.Conversion);
        if (baseQuantity.IsFailure)
        {
            return Result.Failure<Guid>(baseQuantity.Error);
        }

        decimal signedBaseDifference = Math.Sign(command.Difference) * baseQuantity.Value;
        var lineId = Guid.NewGuid();
        Result<DocumentLineProvenance> provenance = catalog.CaptureProvenance();
        if (provenance.IsFailure)
        {
            return Result.Failure<Guid>(provenance.Error);
        }

        Result<DocumentLine> line = DocumentLine.Create(
            lineId, document.Id, command.MaterialId, DocumentLineType.Normal,
            Math.Abs(command.Difference), command.UnitId, baseQuantity.Value,
            null, null, null, provenance: provenance.Value);
        Result<AdjustmentLine> adjustmentLine = AdjustmentLine.Create(
            lineId, document.Id, signedBaseDifference, command.Reason);
        if (line.IsFailure || adjustmentLine.IsFailure)
        {
            return Result.Failure<Guid>(line.IsFailure ? line.Error : adjustmentLine.Error);
        }

        context.DocumentLines.Add(line.Value);
        context.AdjustmentLines.Add(adjustmentLine.Value);
        Result mutation = document.RegisterDetailMutation();
        if (mutation.IsFailure)
        {
            return Result.Failure<Guid>(mutation.Error);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<Guid>(await AdjustmentLineMutationGuard.RowVersionErrorAsync(
                context, document.Id, command.ExpectedRowVersion, cancellationToken));
        }

        return lineId;
    }
}
