using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Posting;
using Application.Abstractions.Idempotency;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseDocuments.Post;

internal sealed class PostDocumentCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDocumentPostingScopeResolver postingScopeResolver,
    IDocumentPostingCoordinator postingCoordinator)
    : ICommandHandler<PostDocumentCommand, PostDocumentResponse>
{
    public async Task<Result<PostDocumentResponse>> Handle(
        PostDocumentCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Post, cancellationToken))
        {
            return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == command.DocumentId, cancellationToken);

        if (document is null)
        {
            return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        if (command.RequiredDocumentType is not null &&
            document.DocumentType != command.RequiredDocumentType)
        {
            return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
        {
            return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.NotFound(command.DocumentId));
        }

        Result<IReadOnlyCollection<Guid>> scopeResult = await postingScopeResolver.ResolveAsync(
            document,
            cancellationToken);

        if (scopeResult.IsFailure)
        {
            return Result.Failure<PostDocumentResponse>(scopeResult.Error);
        }

        foreach (Guid warehouseId in scopeResult.Value.Where(id => id != document.WarehouseId))
        {
            if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                    userContext.UserId, warehouseId, cancellationToken))
            {
                return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.NotFound(command.DocumentId));
            }
        }

        // A reversal document requires review (the routine post action) plus reverse (specific
        // authorization to negate already-posted movements) - M3-PLAN.md §4.6.
        if (document.ReversalOfDocumentId is not null)
        {
            if (!await scopeAuthorizationService.HasPermissionAsync(
                    userContext.UserId, PermissionCodes.WarehouseDocuments.Reverse, cancellationToken))
            {
                return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.Forbidden);
            }

            foreach (Guid warehouseId in scopeResult.Value)
            {
                if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                        userContext.UserId, warehouseId, cancellationToken))
                {
                    return Result.Failure<PostDocumentResponse>(WarehouseDocumentErrors.NotFound(command.DocumentId));
                }
            }
        }

        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(
                command.IdempotencyKey.Value,
                "warehouse-document.post",
                $"{command.DocumentId:D}|{command.ExpectedRowVersion}|{command.RequiredDocumentType?.ToString() ?? "any"}")
            : null;

        Result<PostingOutcome> postResult = await postingCoordinator.PostAsync(
            command.DocumentId,
            command.ExpectedRowVersion,
            userContext.UserId,
            idempotencyRequest,
            cancellationToken);

        if (postResult.IsFailure)
        {
            return Result.Failure<PostDocumentResponse>(postResult.Error);
        }

        return new PostDocumentResponse(
            postResult.Value.DocumentId,
            postResult.Value.Warnings
                .Select(warning => new PostDocumentWarningResponse(
                    warning.Code,
                    // The producing service (e.g. InventoryFreezePolicyService) already localized the
                    // sentence onto the warning. Re-deriving it here from the code would need a
                    // catalogue entry per warning code and silently degrade to the generic Unmapped
                    // sentence whenever one is missing, so the service-owned text is passed through.
                    warning.Message,
                    warning.CountId,
                    warning.WarehouseId))
                .ToList());
    }
}
