using Application.Abstractions.Data;
using Application.Abstractions.Policies;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentLines;
using Domain.TransferInfos;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Application.Warehouses;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.TransferInfos;

internal sealed class TransferSubmissionValidator(
    IApplicationDbContext context,
    ITransferPolicyService transferPolicyService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions) : IDocumentSubmissionValidator
{
    public DocumentType DocumentType => DocumentType.Transfer;

    public async Task<Result> ValidateAsync(
        WarehouseDocument document,
        IReadOnlyList<DocumentLine> lines,
        CancellationToken cancellationToken)
    {
        if (document.ReversalOfDocumentId is not null)
        {
            return Result.Success();
        }

        // R11 (decision D-RAE-01): individual asset transfer is deferred to v2, so a Transfer may not
        // carry an Asset line. Refused here - the authoritative choke point - so no asset row is ever
        // relocated and no "Transferred" movement is ever written in v1.
        if (lines.Any(line => line.LineType == DocumentLineType.Asset))
        {
            return Result.Failure(TransferInfoErrors.AssetLineNotSupported(document.Id));
        }

        TransferInfo? transferInfo = await context.TransferInfos
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == document.Id, cancellationToken);

        if (transferInfo is null)
        {
            return Result.Failure(TransferInfoErrors.Required(document.Id));
        }

        Result destinationResult = await ValidateDestinationAsync(context, document, transferInfo, cancellationToken);

        if (destinationResult.IsFailure)
        {
            return destinationResult;
        }

        Result policyResult = await transferPolicyService.EnsureTransferAllowedAsync(
            document.WarehouseId,
            transferInfo.DestinationWarehouseId,
            cancellationToken);

        if (policyResult.IsFailure)
        {
            return policyResult;
        }

        // G-2 (individual asset transfer) is deferred to v2: the guard above refuses every Asset
        // line, so the asset-selection rules are no longer reachable from this validator.
        return Result.Success();
    }

    internal async Task<Result> ValidateDestinationAsync(
        IApplicationDbContext context,
        WarehouseDocument document,
        TransferInfo transferInfo,
        CancellationToken cancellationToken)
    {
        if (transferInfo.DestinationWarehouseId == document.WarehouseId)
        {
            return Result.Failure(TransferInfoErrors.DestinationSameAsSource(document.Id, document.WarehouseId));
        }

        Warehouse? destination = await context.Warehouses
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
