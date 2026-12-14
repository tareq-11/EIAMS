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

namespace Application.WarehouseDocuments.Reject;

internal sealed class RejectDocumentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService,
    IOptions<WarehouseDocumentIdempotencyOptions> idempotencyOptions)
    : ICommandHandler<RejectDocumentCommand>
{
    public Task<Result> Handle(RejectDocumentCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            ct => HandleInTransactionAsync(command, ct),
            cancellationToken);

    private async Task<Result> HandleInTransactionAsync(RejectDocumentCommand command, CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Reject, cancellationToken))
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
                "warehouse-document.reject",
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

        Result rejectResult = document.Reject(command.Reason);

        if (rejectResult.IsFailure)
        {
            return rejectResult;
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
