using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.Messaging;
using Application.Abstractions.WarehouseDocuments;
using Application.WarehouseDocuments.Create;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryAdjustments.CreateFromCount;

internal sealed class CreateAdjustmentFromCountCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IWarehouseDocumentDraftFactory draftFactory,
    IDatabaseExceptionClassifier databaseExceptionClassifier,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService,
    IOptions<WarehouseDocumentIdempotencyOptions> idempotencyOptions)
    : ICommandHandler<CreateAdjustmentFromCountCommand, Guid>
{
    public async Task<Result<Guid>> Handle(CreateAdjustmentFromCountCommand command, CancellationToken cancellationToken)
    {
        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(
                command.IdempotencyKey.Value,
                "inventory-adjustment.create-from-count",
                $"{command.CountId:D}")
            : null;

        return await transaction.ExecuteAsync(
            ct => CreateInTransactionAsync(command, idempotencyRequest, ct),
            cancellationToken);
    }

    private async Task<Result<Guid>> CreateInTransactionAsync(
        CreateAdjustmentFromCountCommand command,
        IdempotencyRequest? idempotencyRequest,
        CancellationToken cancellationToken)
    {
        if (!await AdjustmentWriteAuthorization.HasCreateAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        InventoryCount? count = await context.InventoryCounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.CountId, cancellationToken);
        if (count is null)
        {
            return Result.Failure<Guid>(InventoryCountErrors.NotFound(command.CountId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, count.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(InventoryCountErrors.NotFound(command.CountId));
        }

        if (idempotencyOptions.Value.RequireKey && !command.IdempotencyKey.HasValue)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.IdempotencyKeyRequired);
        }

        if (count.Status != InventoryCountStatus.Closed)
        {
            return Result.Failure<Guid>(InventoryCountErrors.NotFound(command.CountId));
        }

        if (idempotencyRequest is not null)
        {
            Result<IdempotencyReplay<Guid>> begin = await idempotencyService.TryBeginAsync<Guid>(
                idempotencyRequest, userContext.UserId, cancellationToken);
            if (begin.IsFailure)
            {
                return Result.Failure<Guid>(begin.Error);
            }
            if (begin.Value.HasResponse)
            {
                return begin.Value.Response!;
            }
        }

        if (await context.InventoryAdjustments.AnyAsync(item => item.CountId == count.Id, cancellationToken))
        {
            return Result.Failure<Guid>(InventoryAdjustmentErrors.AlreadyExistsForCount(count.Id));
        }

        var variances = await (
                from countLine in context.InventoryCountLines.AsNoTracking()
                join material in context.Materials.AsNoTracking() on countLine.MaterialId equals material.Id
                where countLine.CountId == count.Id && countLine.Difference != null && countLine.Difference != 0
                select new
                {
                    CountLine = countLine,
                    material.MaterialKind,
                    material.CatalogVersion,
                    material.TrackingType,
                    material.BaseUnitId
                })
            .ToListAsync(cancellationToken);

        if (variances.Count == 0)
        {
            return Result.Failure<Guid>(InventoryCountErrors.SnapshotEmpty(count.Id));
        }

        // A9: a variance on an asset-tracked material cannot be settled by a quantity adjustment
        // (its balance is 0/1 and asset movement documents settle it instead) and must never be
        // silently dropped from a mixed variance set. The refusal is all-or-nothing: no
        // adjustment, no document. A dedicated error replaces the old misleading SnapshotEmpty.
        if (variances.Any(item => item.MaterialKind == Domain.Materials.MaterialKind.Asset))
        {
            return Result.Failure<Guid>(InventoryCountErrors.AssetVarianceNotSettleable);
        }

        Result<WarehouseDocument> document = await draftFactory.CreateAsync(
            count.WarehouseId, DocumentType.Adjustment, cancellationToken);
        if (document.IsFailure)
        {
            return Result.Failure<Guid>(document.Error);
        }

        Result<InventoryAdjustment> adjustment = InventoryAdjustment.Create(
            document.Value.Id, count.Id, AdjustmentKind.CountVariance, "تسوية فروقات جرد");
        if (adjustment.IsFailure)
        {
            return Result.Failure<Guid>(adjustment.Error);
        }

        context.WarehouseDocuments.Add(document.Value);
        context.InventoryAdjustments.Add(adjustment.Value);

        foreach (var variance in variances.Where(item => item.MaterialKind != Domain.Materials.MaterialKind.Asset))
        {
            if (variance.CountLine.Difference is not decimal difference)
            {
                return Result.Failure<Guid>(InventoryCountErrors.SnapshotEmpty(count.Id));
            }
            var lineId = Guid.NewGuid();
            Result<DocumentLineProvenance> provenance = DocumentLineProvenance.Create(
                variance.CatalogVersion,
                variance.MaterialKind,
                variance.TrackingType,
                variance.BaseUnitId);
            if (provenance.IsFailure)
            {
                return Result.Failure<Guid>(provenance.Error);
            }

            Result<DocumentLine> line = DocumentLine.Create(lineId, document.Value.Id,
                variance.CountLine.MaterialId, DocumentLineType.Normal, Math.Abs(difference),
                variance.BaseUnitId, Math.Abs(difference), null, null, null, provenance: provenance.Value);
            Result<AdjustmentLine> adjustmentLine = AdjustmentLine.Create(lineId, document.Value.Id,
                difference, variance.CountLine.VarianceReason!);
            if (line.IsFailure || adjustmentLine.IsFailure)
            {
                return Result.Failure<Guid>(line.IsFailure ? line.Error : adjustmentLine.Error);
            }

            context.DocumentLines.Add(line.Value);
            context.AdjustmentLines.Add(adjustmentLine.Value);
        }

        try
        {
            if (idempotencyRequest is not null)
            {
                idempotencyService.Complete(idempotencyRequest, userContext.UserId, document.Value.Id);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseExceptionClassifier.IsUniqueConstraintViolation(exception))
        {
            return Result.Failure<Guid>(InventoryAdjustmentErrors.AlreadyExistsForCount(count.Id));
        }

        return document.Value.Id;
    }
}
