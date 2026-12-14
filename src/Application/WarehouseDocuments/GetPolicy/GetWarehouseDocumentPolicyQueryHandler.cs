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
using Application.Warehouses;
using Application.DocumentLines;
using Domain.AssetMovementHistories;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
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
    IDateTimeProvider dateTimeProvider,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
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
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken))
        {
            return Result.Failure<WarehouseDocumentPolicyResponse>(WarehouseDocumentErrors.Forbidden);
        }

        WarehouseDocument? document = await context.WarehouseDocuments
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == query.DocumentId, cancellationToken);

        if (document is null)
        {
            return Result.Failure<WarehouseDocumentPolicyResponse>(WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, document.WarehouseId, cancellationToken))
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

            IReadOnlyCollection<Guid> submitWarehouseIds = [document.WarehouseId];
            bool canCheckCapabilities = document.ReversalOfDocumentId is null;
            if (canCheckCapabilities)
            {
                Result<IReadOnlyCollection<Guid>> resolved = await postingScopeResolver.ResolveAsync(document, cancellationToken);
                if (resolved.IsFailure)
                {
                    AddBlocker(blockers, Submit, resolved.Error);
                    canCheckCapabilities = false;
                }
                else
                {
                    submitWarehouseIds = resolved.Value;
                }
            }

            Result lineValidation = await DocumentLineSubmissionValidator.ValidateAsync(
                context,
                document,
                lines,
                assetCreationOptions.Value,
                submissionValidators,
                cancellationToken,
                canCheckCapabilities ? capabilityCheckService : null,
                submitWarehouseIds);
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

        // D-ADJ-01 (BDM v1.2.0): adjustments may post directly from Draft; every other type must
        // be Submitted first (mirrors WarehouseDocument.ValidateForPosting).
        bool postingLegal = document.DocumentStatus == DocumentStatus.Submitted ||
            document.DocumentType == DocumentType.Adjustment && document.DocumentStatus == DocumentStatus.Draft;

        bool postCandidate = postingLegal &&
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

        // D-ADJ-01 (BDM v1.2.0): a disposal is terminal and can never be reversed. The policy must
        // not advertise an action the command path always rejects with
        // Disposals.ReversalNotAllowed (CreateReversalDocumentCommandHandler /
        // AdjustmentReversalSideEffectStrategy), so surface the same guard before the user clicks.
        if (reverseCandidate && document.DocumentType == DocumentType.Adjustment)
        {
            AdjustmentKind? adjustmentKind = await context.InventoryAdjustments.AsNoTracking()
                .Where(item => item.Id == document.Id)
                .Select(item => (AdjustmentKind?)item.AdjustmentKind)
                .SingleOrDefaultAsync(cancellationToken);
            if (adjustmentKind == AdjustmentKind.Disposal)
            {
                AddBlocker(blockers, Reverse, InventoryAdjustmentErrors.DisposalReversalNotAllowed(document.Id));
            }
        }

        if (reverseCandidate)
        {
            // G-1: a posted Receiving whose goods were already issued, transferred out, or adjusted
            // downstream cannot be reversed. Surface the guard before the user clicks, mirroring the
            // posting-time ReceivingReversalGuardSideEffectStrategy.
            Error? receivingGuard = await EvaluateReceivingReversalGuardAsync(document, cancellationToken);
            if (receivingGuard is not null)
            {
                AddBlocker(blockers, Reverse, receivingGuard);
            }

            // G-2: a posted Transfer whose moved assets were used downstream cannot be reversed,
            // mirroring TransferReversalGuardSideEffectStrategy.
            Error? transferGuard = await EvaluateTransferReversalGuardAsync(document, cancellationToken);
            if (transferGuard is not null)
            {
                AddBlocker(blockers, Reverse, transferGuard);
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
    /// Evaluates the G-1 reversal guard for a posted Receiving document, mirroring the
    /// posting-time <c>ReceivingReversalGuardSideEffectStrategy</c>: any outbound movement
    /// (Issue, TransferOut, AdjustmentOut) for the same warehouse and one of the receipt's
    /// materials, posted at or after the receipt, is a dependent that blocks reversal, as is
    /// any row referencing a receipt-registered asset through the Restrict FKs to Asset
    /// (custodies - any status, including Closed - document-line asset selections, and
    /// inventory-count lines). Dependent rows are summed into the asset-count component of
    /// <see cref="WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream"/>, following
    /// the strategy's count semantics. The strategy's (b) source-asset downstream-usage count
    /// component is not reproduced here, and no counts are surfaced on the policy wire - the
    /// blocker carries code/message only.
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

        // BE-INF-BUG-004a: rows referencing a receipt-registered asset through a Restrict FK
        // would make the reversal's asset deletion fail at posting time, so they block here
        // too. Any row counts (Closed custodies included), mirroring
        // ReceivingReversalGuardSideEffectStrategy.CountAssetDependentReferencesAsync.
        Guid[] sourceLineIds = await context.DocumentLines.AsNoTracking()
            .Where(line => line.DocumentId == document.Id)
            .Select(line => line.Id)
            .ToArrayAsync(cancellationToken);

        Guid[] sourceAssetIds = await context.Assets.AsNoTracking()
            .Where(asset => asset.ReceiptLineId != null && sourceLineIds.Contains(asset.ReceiptLineId.Value))
            .Select(asset => asset.Id)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        int dependentReferenceCount = 0;
        if (sourceAssetIds.Length > 0)
        {
            int custodyCount = await context.Custodies.AsNoTracking()
                .CountAsync(custody => sourceAssetIds.Contains(custody.AssetId), cancellationToken);

            int selectionCount = await context.DocumentLineAssetSelections.AsNoTracking()
                .CountAsync(selection => sourceAssetIds.Contains(selection.AssetId), cancellationToken);

            int countLineCount = await context.InventoryCountLines.AsNoTracking()
                .CountAsync(
                    line => line.AssetId != null && sourceAssetIds.Contains(line.AssetId.Value),
                    cancellationToken);

            dependentReferenceCount = custodyCount + selectionCount + countLineCount;
        }

        return downstreamMovementCount == 0 && dependentReferenceCount == 0
            ? null
            : WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream(
                document.Id,
                document.WarehouseId,
                downstreamMovementCount,
                dependentReferenceCount);
    }

    /// <summary>
    /// Evaluates the G-2 reversal guard for a posted Transfer document, mirroring the posting-time
    /// <c>TransferReversalGuardSideEffectStrategy</c>: an asset the transfer moved whose latest asset
    /// movement is no longer this document's <c>Transferred</c> (or that carries an active custody, or
    /// whose derived status is Disposed) is a dependent that blocks reversal.
    /// </summary>
    private async Task<Error?> EvaluateTransferReversalGuardAsync(
        WarehouseDocument document,
        CancellationToken cancellationToken)
    {
        if (document.DocumentType != DocumentType.Transfer || document.PostedAtUtc is null)
        {
            return null;
        }

        Guid[] movedAssetIds = await context.AssetMovementHistories.AsNoTracking()
            .Where(history =>
                history.DocumentId == document.Id &&
                history.MovementType == AssetMovementType.Transferred)
            .Select(history => history.AssetId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (movedAssetIds.Length == 0)
        {
            return null;
        }

        List<AssetMovementHistory> histories = await context.AssetMovementHistories.AsNoTracking()
            .Where(history => movedAssetIds.Contains(history.AssetId))
            .ToListAsync(cancellationToken);

        var blocked = new HashSet<Guid>();

        foreach (Guid assetId in movedAssetIds)
        {
            AssetMovementHistory? latest = histories
                .Where(history => history.AssetId == assetId)
                .OrderByDescending(history => history.MovedAtUtc)
                .ThenByDescending(history => history.Id)
                .FirstOrDefault();

            if (latest is null ||
                latest.DocumentId != document.Id ||
                latest.MovementType != AssetMovementType.Transferred)
            {
                blocked.Add(assetId);
            }
        }

        Guid[] activeCustodyAssetIds = await context.Custodies.AsNoTracking()
            .Where(custody => movedAssetIds.Contains(custody.AssetId) && custody.Status == CustodyStatus.Active)
            .Select(custody => custody.AssetId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        foreach (Guid assetId in activeCustodyAssetIds)
        {
            blocked.Add(assetId);
        }

        Guid[] disposedAssetIds = await context.AssetCurrentStatuses.AsNoTracking()
            .Where(view => movedAssetIds.Contains(view.AssetId) && view.CurrentStatus == AssetCurrentStatus.Disposed)
            .Select(view => view.AssetId)
            .ToArrayAsync(cancellationToken);

        foreach (Guid assetId in disposedAssetIds)
        {
            blocked.Add(assetId);
        }

        return blocked.Count == 0
            ? null
            : WarehouseDocumentErrors.TransferReversalBlockedByDownstream(
                document.Id,
                document.WarehouseId,
                0,
                blocked.Count);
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
        else if (!migrationOptions.Value.UseOperationCapabilities && !warehouse.CanHoldStock)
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
            context, document, lines, assetCreationOptions.Value, submissionValidators, cancellationToken,
            capabilityCheckService, scopeResult.Value);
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
                        $"المادة '{materialId}' تتطلب كمية {quantity} بينما المتاح حالياً {available}."));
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
