using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Warehouses;
using Application.Abstractions.Materials;
using Application.Abstractions.Messaging;
using Application.Abstractions.Posting;
using Application.DocumentLines;
using Application.WarehouseDocuments.Create;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.Submit;

internal sealed class SubmitDocumentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IMaterialOperationLock materialLock,
    IWarehouseOperationLock warehouseOperationLock,
    IDocumentPostingScopeResolver postingScopeResolver,
    ICapabilityCheckService capabilityCheckService,
    IOptions<AssetCreationOptions> assetCreationOptions,
    IEnumerable<IDocumentSubmissionValidator> typeValidators,
    IIdempotencyService idempotencyService,
    IOptions<WarehouseDocumentIdempotencyOptions> idempotencyOptions)
    : ICommandHandler<SubmitDocumentCommand>
{
    public Task<Result> Handle(SubmitDocumentCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            ct => SubmitInTransactionAsync(command, ct),
            cancellationToken);

    private async Task<Result> SubmitInTransactionAsync(
        SubmitDocumentCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Submit, cancellationToken))
        {
            return Result.Failure(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments
            .SingleOrDefaultAsync(d => d.Id == command.DocumentId, cancellationToken);

        if (document is null)
        {
            return Result.Failure(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        if (idempotencyOptions.Value.RequireKey && !command.IdempotencyKey.HasValue)
        {
            return Result.Failure(WarehouseDocumentErrors.IdempotencyKeyRequired);
        }

        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(
                command.IdempotencyKey.Value,
                "warehouse-document.submit",
                $"{command.DocumentId:D}|{command.ExpectedRowVersion}")
            : null;

        if (idempotencyRequest is not null)
        {
            Result<IdempotencyReplay<Guid>> begin = await idempotencyService.TryBeginAsync<Guid>(
                idempotencyRequest, userContext.UserId, cancellationToken);
            if (begin.IsFailure)
            {
                return Result.Failure(begin.Error);
            }
            if (begin.Value.HasResponse)
            {
                return Result.Success();
            }
        }

        if (document.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(WarehouseDocumentErrors.RowVersionMismatch(
                command.DocumentId,
                command.ExpectedRowVersion,
                document.RowVersion));
        }

        // Submitting is what makes a document "operationally used" for the catalog, so it locks the
        // same material rows a classification edit locks. Without it, a catalog edit could read a
        // still-draft document, pass the operational-use guard, and commit a classification change
        // after this submit had already validated the lines against the older catalog revision.
        IReadOnlyCollection<Guid> validationWarehouseIds = [document.WarehouseId];
        if (document.ReversalOfDocumentId is null)
        {
            Result<IReadOnlyCollection<Guid>> scopeResult = await postingScopeResolver.ResolveAsync(document, cancellationToken);
            if (scopeResult.IsFailure)
            {
                return Result.Failure(scopeResult.Error);
            }

            validationWarehouseIds = scopeResult.Value;
            await warehouseOperationLock.AcquireAsync(scopeResult.Value, cancellationToken);
            List<Guid> materialIds = await context.DocumentLines
                .AsNoTracking()
                .Where(line => line.DocumentId == command.DocumentId)
                .Select(line => line.MaterialId)
                .Distinct()
                .ToListAsync(cancellationToken);

            await materialLock.AcquireAsync(materialIds, cancellationToken);
        }

        Result lineValidationResult = await DocumentLineSubmissionValidator.ValidateAsync(
            context,
            document,
            assetCreationOptions.Value,
            typeValidators,
            cancellationToken,
            capabilityCheckService,
            validationWarehouseIds);

        if (lineValidationResult.IsFailure)
        {
            return lineValidationResult;
        }

        Result submitResult = document.Submit();

        if (submitResult.IsFailure)
        {
            return submitResult;
        }

        try
        {
            if (idempotencyRequest is not null)
            {
                idempotencyService.Complete(idempotencyRequest, userContext.UserId, document.Id);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            int? currentRowVersion = await context.WarehouseDocuments
                .AsNoTracking()
                .Where(d => d.Id == command.DocumentId)
                .Select(d => (int?)d.RowVersion)
                .SingleOrDefaultAsync(cancellationToken);

            return Result.Failure(WarehouseDocumentErrors.RowVersionMismatch(
                command.DocumentId,
                command.ExpectedRowVersion,
                currentRowVersion));
        }

        return Result.Success();
    }
}
