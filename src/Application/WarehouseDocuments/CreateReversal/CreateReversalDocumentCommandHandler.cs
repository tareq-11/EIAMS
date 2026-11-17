using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Numbering;
using Application.Abstractions.Idempotency;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseDocuments.CreateReversal;

internal sealed class CreateReversalDocumentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReferenceNumberGenerator referenceNumberGenerator,
    IDatabaseExceptionClassifier databaseExceptionClassifier,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService)
    : ICommandHandler<CreateReversalDocumentCommand, Guid>
{
    public Task<Result<Guid>> Handle(
        CreateReversalDocumentCommand command,
        CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => HandleInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result<Guid>> HandleInTransactionAsync(
        CreateReversalDocumentCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Reverse, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? source = await context.WarehouseDocuments
            .SingleOrDefaultAsync(d => d.Id == command.SourceDocumentId, cancellationToken);

        if (source is null)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.SourceDocumentId));
        }

        if (command.RequiredDocumentType is not null &&
            source.DocumentType != command.RequiredDocumentType)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.SourceDocumentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, source.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotFound(command.SourceDocumentId));
        }

        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(
                command.IdempotencyKey.Value,
                "warehouse-document.create-reversal",
                $"{command.SourceDocumentId:D}|{command.RequiredDocumentType?.ToString() ?? "any"}")
            : null;

        if (idempotencyRequest is not null)
        {
            Result<IdempotencyReplay<Guid>> beginResult = await idempotencyService.TryBeginAsync<Guid>(
                idempotencyRequest,
                userContext.UserId,
                cancellationToken);

            if (beginResult.IsFailure)
            {
                return Result.Failure<Guid>(beginResult.Error);
            }

            if (beginResult.Value.HasResponse)
            {
                return beginResult.Value.Response;
            }
        }

        // Only a Posted, non-reversal document may be reversed (M3-PLAN.md §1.6): this single check
        // rules out Draft/Submitted/Rejected/Cancelled/Reversed sources and "reversing a reversal".
        if (source.DocumentStatus != DocumentStatus.Posted || source.ReversalOfDocumentId is not null)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.NotEligibleForReversal(source.Id, source.DocumentStatus));
        }

        if (source.DocumentType == DocumentType.Adjustment)
        {
            AdjustmentKind? kind = await context.InventoryAdjustments.AsNoTracking()
                .Where(item => item.Id == source.Id)
                .Select(item => (AdjustmentKind?)item.AdjustmentKind)
                .SingleOrDefaultAsync(cancellationToken);
            if (kind == AdjustmentKind.Disposal)
            {
                return Result.Failure<Guid>(InventoryAdjustmentErrors.DisposalReversalNotAllowed(source.Id));
            }

            if (string.IsNullOrWhiteSpace(command.Reason))
            {
                return Result.Failure<Guid>(InventoryAdjustmentErrors.ReasonRequired);
            }
        }

        if (command.RowVersion.HasValue && source.RowVersion != command.RowVersion.Value)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.RowVersionMismatch(
                source.Id, command.RowVersion.Value, source.RowVersion));
        }

        bool alreadyReversed = await context.WarehouseDocuments
            .AnyAsync(d => d.ReversalOfDocumentId == source.Id, cancellationToken);

        if (alreadyReversed)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.AlreadyReversed(source.Id));
        }

        Warehouse warehouse = await context.Warehouses.SingleAsync(w => w.Id == source.WarehouseId, cancellationToken);

        Result<AllocatedDocumentReference> referenceResult = await referenceNumberGenerator.AllocateIdentityAsync(
            warehouse.SiteId,
            source.DocumentType,
            cancellationToken);

        if (referenceResult.IsFailure)
        {
            return Result.Failure<Guid>(referenceResult.Error);
        }

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            source.WarehouseId,
            source.DocumentType,
            referenceResult.Value.ReferenceNumber,
            source.Id,
            referenceResult.Value.SiteId,
            referenceResult.Value.Year,
            referenceResult.Value.Sequence);

        reversal.SetPendingLifecycleReason(command.Reason);

        context.WarehouseDocuments.Add(reversal);

        List<DocumentLine> sourceLines = await context.DocumentLines
            .Where(l => l.DocumentId == source.Id)
            .OrderBy(l => l.CreatedAtUtc)
            .ThenBy(l => l.Id)
            .ToListAsync(cancellationToken);

        foreach (DocumentLine sourceLine in sourceLines)
        {
            Result<DocumentLine> lineResult = DocumentLine.Create(
                Guid.NewGuid(),
                reversal.Id,
                sourceLine.MaterialId,
                sourceLine.LineType,
                sourceLine.Quantity,
                sourceLine.UnitId,
                sourceLine.BaseQuantity,
                sourceLine.UnitPrice,
                sourceLine.BatchNumber,
                sourceLine.ExpiryDate,
                sourceLine.OpeningType,
                sourceLine.Id,
                sourceLine.Provenance);

            if (lineResult.IsFailure)
            {
                return Result.Failure<Guid>(lineResult.Error);
            }

            context.DocumentLines.Add(lineResult.Value);
        }

        try
        {
            if (idempotencyRequest is not null)
            {
                idempotencyService.Complete(idempotencyRequest, userContext.UserId, reversal.Id);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseExceptionClassifier.IsUniqueConstraintViolation(
            exception,
            "ix_warehouse_documents_reversal_of_document_id"))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.AlreadyReversed(source.Id));
        }

        return reversal.Id;
    }
}
