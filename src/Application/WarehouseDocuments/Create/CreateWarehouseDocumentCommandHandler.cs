using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.Messaging;
using Application.Abstractions.WarehouseDocuments;
using Application.InventoryAdjustments;
using Domain.Common;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.Create;

internal sealed class CreateWarehouseDocumentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IWarehouseDocumentDraftFactory draftFactory,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService,
    IOptions<WarehouseDocumentIdempotencyOptions> idempotencyOptions)
    : ICommandHandler<CreateWarehouseDocumentCommand, Guid>
{
    public async Task<Result<Guid>> Handle(CreateWarehouseDocumentCommand command, CancellationToken cancellationToken)
    {
        // Adjustment (including disposal, which is an adjustment purpose rather than a
        // separate DocumentType) shares the specialized manager-only authorization policy.
        // Ordinary document creation remains create-only.
        bool authorized = command.DocumentType == DocumentType.Adjustment
            ? await AdjustmentWriteAuthorization.HasCreateAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken)
            : await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId,
                PermissionCodes.WarehouseDocuments.Create,
                cancellationToken);

        if (!authorized)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, command.WarehouseId, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        if (idempotencyOptions.Value.RequireKey && !command.IdempotencyKey.HasValue)
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.IdempotencyKeyRequired);
        }

        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(
                command.IdempotencyKey.Value,
                "warehouse-document.create",
                $"{command.WarehouseId:D}|{command.DocumentType}")
            : null;

        return await transaction.ExecuteAsync(
            ct => CreateInTransactionAsync(command, idempotencyRequest, ct),
            cancellationToken);
    }

    private async Task<Result<Guid>> CreateInTransactionAsync(
        CreateWarehouseDocumentCommand command,
        IdempotencyRequest? idempotencyRequest,
        CancellationToken cancellationToken)
    {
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

        Result<WarehouseDocument> documentResult = await draftFactory.CreateAsync(
            command.WarehouseId, command.DocumentType, cancellationToken);
        if (documentResult.IsFailure)
        {
            return Result.Failure<Guid>(documentResult.Error);
        }

        WarehouseDocument document = documentResult.Value;
        context.WarehouseDocuments.Add(document);
        if (idempotencyRequest is not null)
        {
            idempotencyService.Complete(idempotencyRequest, userContext.UserId, document.Id);
        }
        await context.SaveChangesAsync(cancellationToken);
        return document.Id;
    }
}
