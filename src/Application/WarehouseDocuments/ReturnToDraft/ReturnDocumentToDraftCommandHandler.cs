using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.Messaging;
using Application.WarehouseDocuments.Create;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.ReturnToDraft;

internal sealed class ReturnDocumentToDraftCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService,
    IOptions<WarehouseDocumentIdempotencyOptions> idempotencyOptions)
    : ICommandHandler<ReturnDocumentToDraftCommand>
{
    public Task<Result> Handle(ReturnDocumentToDraftCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            ct => HandleInTransactionAsync(command, ct),
            cancellationToken);

    private async Task<Result> HandleInTransactionAsync(ReturnDocumentToDraftCommand command, CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Revise, cancellationToken))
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
                "warehouse-document.return-to-draft",
                $"{command.DocumentId:D}|{command.ExpectedRowVersion}|{command.Reason}")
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

        Result returnResult = document.ReturnToDraft(command.Reason);

        if (returnResult.IsFailure)
        {
            return returnResult;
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
