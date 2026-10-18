using Application.Abstractions.Authentication;
using Application.Abstractions.Assets;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Application.Abstractions.Policy;
using Application.Abstractions.Posting;
using Application.Abstractions.Storage;
using Application.Abstractions.Warehouses;
using Application.DocumentLines;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.GetPolicy;

internal sealed class GetWarehouseDocumentPolicyQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDocumentPostingScopeResolver postingScopeResolver,
    IInventoryFreezePolicyService freezePolicyService,
    ICapabilityCheckService capabilityCheckService,
    IEnumerable<IDocumentSubmissionValidator> submissionValidators,
    IOptions<AssetCreationOptions> assetCreationOptions,
    IOptions<AttachmentStorageOptions> attachmentStorageOptions,
    IDateTimeProvider dateTimeProvider)
    : IQueryHandler<GetWarehouseDocumentPolicyQuery, WarehouseDocumentPolicyResponse>
{
    private const string Edit = "Edit";
    private const string Submit = "Submit";
    private const string Post = "Post";
    private const string Reject = "Reject";
    private const string Revise = "Revise";
    private const string Cancel = "Cancel";
    private const string Reverse = "Reverse";
    private const string UploadAttachment = "UploadAttachment";
    private const string DeleteAttachment = "DeleteAttachment";

    public async Task<Result<WarehouseDocumentPolicyResponse>> Handle(
        GetWarehouseDocumentPolicyQuery query,
        CancellationToken cancellationToken)
    {
        WarehouseDocument? document = await context.WarehouseDocuments
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == query.DocumentId, cancellationToken);

        if (document is null || !await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.View, cancellationToken))
        {
            return Result.Failure<WarehouseDocumentPolicyResponse>(WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        var blockers = new List<DocumentPolicyBlockerResponse>();
        var warnings = new List<DocumentPolicyAdvisoryResponse>();
        var actions = new List<DocumentActionAvailabilityResponse>();

        bool canEdit = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Edit, cancellationToken);
        bool canSubmit = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Submit, cancellationToken);
        bool canCancel = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Cancel, cancellationToken);
        bool canPost = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Post, cancellationToken);
        bool canReject = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Reject, cancellationToken);
        bool canReverse = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Reverse, cancellationToken);
        bool canRevise = await HasPermissionAsync(document, PermissionCodes.WarehouseDocuments.Revise, cancellationToken);

        AddSimpleAction(actions, Edit, document.DocumentStatus == DocumentStatus.Draft, canEdit);
        AddSimpleAction(actions, UploadAttachment, document.DocumentStatus == DocumentStatus.Draft, canEdit);
        AddSimpleAction(actions, DeleteAttachment, document.DocumentStatus == DocumentStatus.Draft, canEdit, confirmation: true);
        AddSimpleAction(actions, Reject, document.DocumentStatus == DocumentStatus.Submitted, canReject, confirmation: true, reasonRequired: true);
        AddSimpleAction(actions, Revise, document.DocumentStatus == DocumentStatus.Rejected, canRevise, reasonRequired: true);
        AddSimpleAction(
            actions,
            Cancel,
            document.DocumentStatus is DocumentStatus.Draft or DocumentStatus.Submitted or DocumentStatus.Rejected,
            canCancel,
            confirmation: true,
            reasonRequired: true);

        List<DocumentLine> lines = await context.DocumentLines
            .AsNoTracking()
            .Where(line => line.DocumentId == document.Id)
            .OrderBy(line => line.CreatedAtUtc)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);

        bool submitReady = document.DocumentStatus == DocumentStatus.Draft && canSubmit;
        if (submitReady)
        {
            if (string.IsNullOrWhiteSpace(document.PaperDocumentNumber) || document.PaperDocumentYear is null)
            {
                AddBlocker(blockers, Submit, WarehouseDocumentErrors.PaperReferenceRequired(document.Id));
            }

            Result lineValidation = await DocumentLineSubmissionValidator.ValidateAsync(
                context,
                document,
                lines,
                assetCreationOptions.Value,
                submissionValidators,
                cancellationToken);
            if (lineValidation.IsFailure)
            {
                AddBlocker(blockers, Submit, lineValidation.Error);
            }
        }

        AddEvaluatedAction(actions, blockers, Submit, submitReady);

        DocumentAttachment? satisfyingSignedOriginal = document.SignedCopyAttachmentId is null
            ? null
            : await context.DocumentAttachments.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == document.SignedCopyAttachmentId &&
                        item.DocumentId == document.Id &&
                        item.AttachmentType == AttachmentType.SignedOriginal &&
                        item.IsActive,
                cancellationToken);

        bool signedOriginalSatisfied = satisfyingSignedOriginal is not null;

        bool postCandidate = document.DocumentStatus == DocumentStatus.Submitted &&
                             canPost &&
                             (document.ReversalOfDocumentId is null || canReverse);
        if (postCandidate)
        {
            await EvaluatePostingReadinessAsync(document, lines, signedOriginalSatisfied, blockers, warnings, cancellationToken);
        }

        AddEvaluatedAction(actions, blockers, Post, postCandidate, confirmation: true);

        bool reversalAlreadyExists = await context.WarehouseDocuments.AsNoTracking()
            .AnyAsync(item => item.ReversalOfDocumentId == document.Id, cancellationToken);
        bool reverseStateSatisfied = document.DocumentStatus == DocumentStatus.Posted &&
                                     document.ReversalOfDocumentId is null &&
                                     !reversalAlreadyExists;
        bool reverseCandidate = reverseStateSatisfied && canReverse;

        if (reverseCandidate)
        {
            // G-1: a posted Receiving whose goods were already issued, transferred out, or adjusted
            // downstream cannot be reversed. Surface the guard before the user clicks, mirroring the
            // posting-time ReceivingReversalGuardSideEffectStrategy.
            Error? reversalGuard = await EvaluateReceivingReversalGuardAsync(document, cancellationToken);
            if (reversalGuard is not null)
            {
                AddBlocker(blockers, Reverse, reversalGuard);
            }
        }

        if (canReverse)
        {
            AddEvaluatedAction(actions, blockers, Reverse, reverseCandidate, confirmation: true, reasonRequired: true);
        }
        else
        {
            // Preserve the "Hidden for missing permission" contract every other action uses.
            AddSimpleAction(actions, Reverse, reverseStateSatisfied, permissionSatisfied: false, confirmation: true, reasonRequired: true);
        }

        AttachmentStorageOptions storage = attachmentStorageOptions.Value;

        return new WarehouseDocumentPolicyResponse(
            document.Id,
            document.DocumentStatus.ToString(),
            document.RowVersion,
            dateTimeProvider.UtcNow,
            signedOriginalSatisfied,
            satisfyingSignedOriginal is null
                ? null
                : new SignedOriginalAttachmentResponse(
                    satisfyingSignedOriginal.Id,
                    satisfyingSignedOriginal.OriginalFilename,
                    satisfyingSignedOriginal.MimeType,
                    satisfyingSignedOriginal.FileSize,
                    satisfyingSignedOriginal.UploadedAtUtc,
                    satisfyingSignedOriginal.UploadedBy,
                    satisfyingSignedOriginal.Checksum),
            storage.MaxFileSizeInBytes,
            storage.AllowedMimeTypes,
            actions,
            blockers,
            warnings);
    }

    /// <summary>
    /// Evaluates the G-1 reversal guard for a posted Receiving document, exactly as the
    /// posting-time <c>ReceivingReversalGuardSideEffectStrategy</c> does: any outbound movement
    /// (Issue, TransferOut, AdjustmentOut) for the same warehouse and one of the receipt's
    /// materials, posted at or after the receipt, is a dependent that blocks reversal.
    /// </summary>
    private async Task<Error?> EvaluateReceivingReversalGuardAsync(
        WarehouseDocument document,
        CancellationToken cancellationToken)
    {
        if (document.DocumentType != DocumentType.Receiving || document.PostedAtUtc is null)
        {
            return null;
        }

        Guid[] materialIds = await context.DocumentLines.AsNoTracking()
            .Where(line => line.DocumentId == document.Id)
            .Select(line => line.MaterialId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (materialIds.Length == 0)
        {
            return null;
        }

        MovementType[] outboundMovementTypes = AssetDownstreamUsageRules.OutboundMovementTypes.ToArray();

        int downstreamMovementCount = await context.StockMovements.AsNoTracking()
            .Where(movement =>
                movement.DocumentId != document.Id &&
                movement.WarehouseId == document.WarehouseId &&
                materialIds.Contains(movement.MaterialId) &&
                movement.PostedAtUtc >= document.PostedAtUtc.Value &&
                movement.QuantityDelta < 0 &&
                outboundMovementTypes.Contains(movement.MovementType))
            .CountAsync(cancellationToken);

        return downstreamMovementCount == 0
            ? null
            : WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream(
                document.Id,
                document.WarehouseId,
                downstreamMovementCount,
                0);
    }

    private async Task EvaluatePostingReadinessAsync(
        WarehouseDocument document,
        List<DocumentLine> lines,
        bool signedOriginalSatisfied,
        List<DocumentPolicyBlockerResponse> blockers,
        List<DocumentPolicyAdvisoryResponse> warnings,
        CancellationToken cancellationToken)
    {
        if (!signedOriginalSatisfied)
        {
            AddBlocker(blockers, Post, WarehouseDocumentErrors.SignedCopyRequired(document.Id));
        }

        Warehouse? warehouse = await context.Warehouses.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == document.WarehouseId, cancellationToken);
        if (warehouse is null)
        {
            AddBlocker(blockers, Post, WarehouseErrors.NotFound(document.WarehouseId));
        }
        else if (warehouse.Status != Status.Active)
        {
            AddBlocker(blockers, Post, WarehouseErrors.Inactive(warehouse.Id));
        }
        else if (!warehouse.CanHoldStock)
        {
            AddBlocker(blockers, Post, WarehouseErrors.CannotHoldStock(warehouse.Id));
        }

        Result<IReadOnlyCollection<Guid>> scopeResult = await postingScopeResolver.ResolveAsync(document, cancellationToken);
        if (scopeResult.IsFailure)
        {
            AddBlocker(blockers, Post, scopeResult.Error);
            return;
        }

        foreach (Guid warehouseId in scopeResult.Value)
        {
            bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
                userContext.UserId,
                PermissionCodes.WarehouseDocuments.Post,
                ScopeType.Warehouse,
                warehouseId,
                cancellationToken);
            if (!authorized)
            {
                blockers.Add(new DocumentPolicyBlockerResponse(
                    Post,
                    "WarehouseDocuments.PostScopeDenied",
                    "صلاحية المراجعة مطلوبة في كل مستودع من المستودعات المعنية."));
                break;
            }

            if (document.ReversalOfDocumentId is not null)
            {
                bool reverseAuthorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
                    userContext.UserId,
                    PermissionCodes.WarehouseDocuments.Reverse,
                    ScopeType.Warehouse,
                    warehouseId,
                    cancellationToken);
                if (!reverseAuthorized)
                {
                    blockers.Add(new DocumentPolicyBlockerResponse(
                        Post,
                        "WarehouseDocuments.ReverseScopeDenied",
                        "صلاحية البناء العكسي مطلوبة في كل مستودع من المستودعات المعنية."));
                    break;
                }
            }
        }

        InventoryFreezeEvaluation freeze = await freezePolicyService.EvaluateProvisionalAsync(scopeResult.Value, cancellationToken);
        if (freeze.BlockingError is not null)
        {
            AddBlocker(blockers, Post, freeze.BlockingError);
        }
        warnings.AddRange(freeze.Warnings.Select(item => new DocumentPolicyAdvisoryResponse(
            item.Code, item.Message, item.CountId, item.WarehouseId)));

        Result validation = await DocumentLineSubmissionValidator.ValidateAsync(
            context, document, lines, assetCreationOptions.Value, submissionValidators, cancellationToken);
        if (validation.IsFailure)
        {
            AddBlocker(blockers, Post, validation.Error);
        }

        if (lines.Count == 0)
        {
            return;
        }

        Guid[] domainIds = await (
            from line in context.DocumentLines.AsNoTracking()
            join material in context.Materials.AsNoTracking() on line.MaterialId equals material.Id
            join family in context.MaterialFamilies.AsNoTracking() on material.FamilyId equals family.Id
            join category in context.MaterialCategories.AsNoTracking() on family.CategoryId equals category.Id
            where line.DocumentId == document.Id
            select category.MaterialDomainId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        OperationType? operation = document.DocumentType switch
        {
            DocumentType.Receiving => OperationType.Receiving,
            DocumentType.Issue => OperationType.Issue,
            DocumentType.Transfer => OperationType.Transfer,
            DocumentType.Return => OperationType.Return,
            DocumentType.Adjustment => OperationType.Adjustment,
            DocumentType.Opening => null,
            _ => null
        };

        if (operation.HasValue && document.ReversalOfDocumentId is null)
        {
            foreach (Guid warehouseId in scopeResult.Value)
            {
                Result capability = await capabilityCheckService.EnsureAllowedBatchAsync(
                    warehouseId, domainIds, operation.Value, cancellationToken);
                if (capability.IsFailure)
                {
                    AddBlocker(blockers, Post, capability.Error);
                }
            }
        }

        if (document.ReversalOfDocumentId is null &&
            document.DocumentType is DocumentType.Issue or DocumentType.Transfer)
        {
            var required = lines.GroupBy(line => line.MaterialId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.BaseQuantity));
            Dictionary<Guid, decimal> balances = await context.InventoryBalances.AsNoTracking()
                .Where(item => item.WarehouseId == document.WarehouseId && required.Keys.Contains(item.MaterialId))
                .ToDictionaryAsync(item => item.MaterialId, item => item.Quantity, cancellationToken);

            foreach ((Guid materialId, decimal quantity) in required)
            {
                if (!balances.TryGetValue(materialId, out decimal available) || available < quantity)
                {
                    blockers.Add(new DocumentPolicyBlockerResponse(
                        Post,
                        "InventoryBalances.InsufficientQuantity",
                        $"Material '{materialId}' requires {quantity} but only {available} is currently available."));
                }
            }
        }
    }

    private Task<bool> HasPermissionAsync(WarehouseDocument document, string permission, CancellationToken cancellationToken) =>
        scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId, permission, ScopeType.Warehouse, document.WarehouseId, cancellationToken);

    private static void AddBlocker(List<DocumentPolicyBlockerResponse> blockers, string action, Error error) =>
        blockers.Add(new DocumentPolicyBlockerResponse(action, error.Code, PolicyReasonAr.For(error.Code)));

    private static void AddEvaluatedAction(
        List<DocumentActionAvailabilityResponse> actions,
        IReadOnlyCollection<DocumentPolicyBlockerResponse> blockers,
        string action,
        bool candidate,
        bool confirmation = false,
        bool reasonRequired = false)
    {
        DocumentPolicyBlockerResponse? blocker = blockers.FirstOrDefault(item => item.Action == action);
        bool allowed = candidate && blocker is null;
        string? reasonCode = blocker?.Code;
        if (reasonCode is null && !candidate)
        {
            reasonCode = "STATE_OR_PERMISSION_NOT_ALLOWED";
        }

        actions.Add(new DocumentActionAvailabilityResponse(
            action, allowed, confirmation, reasonRequired, allowed ? "Enabled" : "Disabled",
            reasonCode,
            reasonCode is null ? null : PolicyReasonAr.For(reasonCode)));
    }

    private static void AddSimpleAction(
        List<DocumentActionAvailabilityResponse> actions,
        string action,
        bool stateSatisfied,
        bool permissionSatisfied,
        bool confirmation = false,
        bool reasonRequired = false)
    {
        bool allowed = stateSatisfied && permissionSatisfied;
        string presentation = allowed ? "Enabled" : "Disabled";
        string? reasonCode = null;
        if (!permissionSatisfied)
        {
            presentation = "Hidden";
            reasonCode = "PERMISSION_DENIED";
        }
        else if (!stateSatisfied)
        {
            reasonCode = "STATE_NOT_ALLOWED";
        }

        actions.Add(new DocumentActionAvailabilityResponse(
            action,
            allowed,
            confirmation,
            reasonRequired,
            presentation,
            reasonCode,
            reasonCode is null ? null : PolicyReasonAr.For(reasonCode)));
    }
}
