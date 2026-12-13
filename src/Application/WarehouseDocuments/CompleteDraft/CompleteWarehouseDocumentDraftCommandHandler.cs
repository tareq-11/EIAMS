using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.Messaging;
using Application.Abstractions.WarehouseDocuments;
using Application.DocumentLines.Add;
using Application.DocumentLineAssetSelections.Add;
using Application.InventoryAdjustments;
using Application.InventoryAdjustments.AddLine;
using Application.IssueTos.Upsert;
using Application.ReceivingInfos.Upsert;
using Application.ReturnInfos.Upsert;
using Application.TransferInfos.Upsert;
using Application.WarehouseDocuments.GetById;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.Materials;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using System.Text.Json;

namespace Application.WarehouseDocuments.CompleteDraft;

internal sealed class CompleteWarehouseDocumentDraftCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IWarehouseDocumentDraftFactory draftFactory,
    IApplicationTransaction transaction,
    IIdempotencyService idempotencyService,
    ICommandHandler<AddDocumentLineCommand, Guid> addDocumentLineHandler,
    ICommandHandler<AddDocumentLineAssetSelectionCommand, Guid> addAssetSelectionHandler,
    ICommandHandler<AddAdjustmentLineCommand, Guid> addAdjustmentLineHandler,
    ICommandHandler<UpsertReceivingInfoCommand> upsertReceivingInfoHandler,
    ICommandHandler<UpsertIssueToCommand> upsertIssueToHandler,
    ICommandHandler<UpsertTransferInfoCommand> upsertTransferInfoHandler,
    ICommandHandler<UpsertReturnInfoCommand> upsertReturnInfoHandler,
    IQueryHandler<GetWarehouseDocumentByIdQuery, WarehouseDocumentDetailsResponse> getDocumentByIdHandler)
    : ICommandHandler<CompleteWarehouseDocumentDraftCommand, WarehouseDocumentDetailsResponse>
{
    public async Task<Result<WarehouseDocumentDetailsResponse>> Handle(
        CompleteWarehouseDocumentDraftCommand command,
        CancellationToken cancellationToken)
    {
        bool hasCreate = command.DocumentType == DocumentType.Adjustment
            ? await AdjustmentWriteAuthorization.HasCreateAndPostPermissionsAsync(
                scopeAuthorizationService, userContext.UserId, cancellationToken)
            : await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Create, cancellationToken);
        bool hasEdit = await scopeAuthorizationService.HasPermissionAsync(
            userContext.UserId, PermissionCodes.WarehouseDocuments.Edit, cancellationToken);
        bool hasView = await scopeAuthorizationService.HasPermissionAsync(
            userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken);
        if (!hasCreate || !hasEdit || !hasView)
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseDocumentErrors.Forbidden);
        }

        if (!await scopeAuthorizationService.CanAccessWarehouseAsync(
                userContext.UserId, command.WarehouseId, cancellationToken))
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        Result detailsValidation = ValidateDetails(command);
        if (detailsValidation.IsFailure)
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(detailsValidation.Error);
        }

        IdempotencyRequest? idempotencyRequest = command.IdempotencyKey.HasValue
            ? IdempotencyRequest.Create(command.IdempotencyKey.Value, "warehouse-document.complete-draft", Canonicalize(command))
            : null;

        return await transaction.ExecuteAsync(
            async ct =>
            {
                using IDisposable nestedTransactions = transaction.JoinNestedTransactions();
                return await CreateAggregateInTransactionAsync(command, idempotencyRequest, ct);
            },
            cancellationToken);
    }

    private async Task<Result<WarehouseDocumentDetailsResponse>> CreateAggregateInTransactionAsync(
        CompleteWarehouseDocumentDraftCommand command,
        IdempotencyRequest? idempotencyRequest,
        CancellationToken cancellationToken)
    {
        if (idempotencyRequest is not null)
        {
            Result<IdempotencyReplay<WarehouseDocumentDetailsResponse>> begin = await idempotencyService.TryBeginAsync<WarehouseDocumentDetailsResponse>(
                idempotencyRequest, userContext.UserId, cancellationToken);
            if (begin.IsFailure)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(begin.Error);
            }
            if (begin.Value.HasResponse)
            {
                return begin.Value.Response!;
            }
        }

        Result<Domain.WarehouseDocuments.WarehouseDocument> createResult = await draftFactory.CreateAsync(
            command.WarehouseId,
            command.DocumentType,
            cancellationToken);
        if (createResult.IsFailure)
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(createResult.Error);
        }

        Domain.WarehouseDocuments.WarehouseDocument document = createResult.Value;
        context.WarehouseDocuments.Add(document);
        if (command.DocumentType == DocumentType.Adjustment)
        {
            Result<InventoryAdjustment> adjustment = InventoryAdjustment.Create(document.Id, null,
                AdjustmentKind.DirectCorrection, command.AdjustmentInfo!.Reason);
            if (adjustment.IsFailure)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(adjustment.Error);
            }
            context.InventoryAdjustments.Add(adjustment.Value);
        }
        if (command.DocumentType == DocumentType.Opening)
        {
            // D-OPEN-02: the as-of date must land inside the same INSERT that
            // creates the spine — the database rule rejects an Opening row
            // without `opening_as_of_date` at creation time, so a late fix-up
            // could never persist. The validator has already guaranteed Opening
            // implies a date; asserting the domain Result (allowed only on a
            // fresh Opening Draft) surfaces any drift with the domain's own
            // error instead of silently dropping the field.
            if (!command.OpeningAsOfDate.HasValue)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(
                    OpeningDocumentErrors.OpeningAsOfDateRequired(document.Id));
            }

            Result openingAsOfDate = document.SetOpeningAsOfDate(command.OpeningAsOfDate.Value);
            if (openingAsOfDate.IsFailure)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(openingAsOfDate.Error);
            }
        }
        await context.SaveChangesAsync(cancellationToken);

        var createdLines = new List<(Guid Id, CompleteWarehouseDocumentDraftLine Request)>();
        foreach (CompleteWarehouseDocumentDraftLine line in command.Lines)
        {
            int expectedRowVersion = await GetCurrentRowVersionAsync(document.Id, cancellationToken);
            if (command.DocumentType == DocumentType.Adjustment)
            {
                Result<Guid> adjustmentLine = await addAdjustmentLineHandler.Handle(new AddAdjustmentLineCommand(
                    document.Id, line.MaterialId, line.Difference!.Value, line.UnitId,
                    line.AdjustmentReason ?? command.AdjustmentInfo!.Reason, expectedRowVersion), cancellationToken);
                if (adjustmentLine.IsFailure)
                {
                    return Result.Failure<WarehouseDocumentDetailsResponse>(adjustmentLine.Error);
                }
                continue;
            }
            Result<Guid> lineResult = await addDocumentLineHandler.Handle(
                new AddDocumentLineCommand(
                    document.Id,
                    line.MaterialId,
                    line.Quantity!.Value,
                    line.UnitId,
                    line.UnitPrice,
                    line.BatchNumber,
                    line.ExpiryDate,
                    line.OpeningType,
                    expectedRowVersion),
                cancellationToken);
            if (lineResult.IsFailure)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(lineResult.Error);
            }
            createdLines.Add((lineResult.Value, line));
        }

        int detailsExpectedRowVersion = await GetCurrentRowVersionAsync(document.Id, cancellationToken);
        Result detailResult = command.DocumentType == DocumentType.Adjustment
            ? Result.Success()
            : await UpsertDetailsAsync(command, document.Id, detailsExpectedRowVersion, cancellationToken);
        if (detailResult.IsFailure)
        {
            return Result.Failure<WarehouseDocumentDetailsResponse>(detailResult.Error);
        }

        if (command.DocumentType is DocumentType.Issue or DocumentType.Return or DocumentType.Transfer)
        {
            foreach ((Guid lineId, CompleteWarehouseDocumentDraftLine requestedLine) in createdLines)
            {
                var persistedLine = await context.DocumentLines.AsNoTracking()
                    .Where(item => item.Id == lineId)
                    .Select(item => new { item.LineType, item.BaseQuantity })
                    .SingleAsync(cancellationToken);
                if (persistedLine.LineType == DocumentLineType.Asset &&
                    (requestedLine.AssetIds is null || requestedLine.AssetIds.Count != persistedLine.BaseQuantity))
                {
                    return Result.Failure<WarehouseDocumentDetailsResponse>(WarehouseDocumentErrors.CompleteDraftAssetSelectionCount(lineId));
                }
                foreach (Guid assetId in requestedLine.AssetIds ?? [])
                {
                    int selectionVersion = await GetCurrentRowVersionAsync(document.Id, cancellationToken);
                    Result<Guid> selection = await addAssetSelectionHandler.Handle(new AddDocumentLineAssetSelectionCommand(
                        document.Id, lineId, assetId, selectionVersion), cancellationToken);
                    if (selection.IsFailure)
                    {
                        return Result.Failure<WarehouseDocumentDetailsResponse>(selection.Error);
                    }
                }
            }
        }

        if (command.DocumentType is DocumentType.Receiving or DocumentType.Opening)
        {
            Result captureResult = await CaptureAssetInputsAsync(document.Id, createdLines, cancellationToken);
            if (captureResult.IsFailure)
            {
                return Result.Failure<WarehouseDocumentDetailsResponse>(captureResult.Error);
            }
        }

        Result<WarehouseDocumentDetailsResponse> response = await getDocumentByIdHandler.Handle(
            new GetWarehouseDocumentByIdQuery(document.Id), cancellationToken);
        if (response.IsSuccess && idempotencyRequest is not null)
        {
            idempotencyService.Complete(idempotencyRequest, userContext.UserId, response.Value);
            await context.SaveChangesAsync(cancellationToken);
        }
        return response;
    }

    /// <summary>
    /// Receiving and Opening create assets, so their asset lines carry one captured identity per
    /// physical unit instead of a selection of assets that already exist. Nothing becomes an
    /// <c>Asset</c> here; the captured rows are the draft-time record that posting turns into assets.
    /// <para>
    /// This is deliberately a different path from the Issue/Return selection block above: that block
    /// requires one <c>AssetIds</c> entry per unit because those documents consume existing assets,
    /// and requiring it here would make Receiving/Opening of an asset-kind material impossible.
    /// </para>
    /// </summary>
    private async Task<Result> CaptureAssetInputsAsync(
        Guid documentId,
        List<(Guid Id, CompleteWarehouseDocumentDraftLine Request)> createdLines,
        CancellationToken cancellationToken)
    {
        if (createdLines.Count == 0)
        {
            return Result.Success();
        }

        Guid[] materialIds = createdLines
            .Select(entry => entry.Request.MaterialId)
            .Distinct()
            .ToArray();

        Dictionary<Guid, Material> materials = await context.Materials
            .AsNoTracking()
            .Where(material => materialIds.Contains(material.Id))
            .ToDictionaryAsync(material => material.Id, cancellationToken);

        // Compared the same way the unique index on assets.asset_number compares, so the pre-check
        // never rejects a pair the database would have accepted.
        string[] requestedAssetNumbers = createdLines
            .SelectMany(entry => entry.Request.AssetInputs ?? [])
            .Select(assetInput => assetInput.AssetNumber?.Trim())
            .Where(assetNumber => !string.IsNullOrEmpty(assetNumber))
            .Select(assetNumber => assetNumber!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        HashSet<string> takenAssetNumbers = requestedAssetNumbers.Length == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await context.Assets
                    .AsNoTracking()
                    .Where(asset => requestedAssetNumbers.Contains(asset.AssetNumber))
                    .Select(asset => asset.AssetNumber)
                    .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

        Guid[] createdLineIds = createdLines.Select(entry => entry.Id).ToArray();
        Dictionary<Guid, decimal> baseQuantityByLineId = await context.DocumentLines
            .AsNoTracking()
            .Where(line => createdLineIds.Contains(line.Id))
            .ToDictionaryAsync(line => line.Id, line => line.BaseQuantity, cancellationToken);

        var capturedAssetNumbers = new HashSet<string>(StringComparer.Ordinal);
        var capturedInputs = new List<DocumentLineAssetInput>();

        foreach ((Guid lineId, CompleteWarehouseDocumentDraftLine requestedLine) in createdLines)
        {
            // A line that was created against this material cannot be a non-asset line, so an
            // unreadable material is left to the submit/post catalog validation rather than guessed at.
            if (!materials.TryGetValue(requestedLine.MaterialId, out Material? material) ||
                !material.RequiresAssetNumber)
            {
                continue;
            }

            IReadOnlyList<AssetInput> assetInputs = requestedLine.AssetInputs ?? [];
            decimal expectedUnits = baseQuantityByLineId[lineId];

            if (assetInputs.Count != expectedUnits)
            {
                return Result.Failure(
                    WarehouseDocumentErrors.CompleteDraftAssetInputCount(lineId, expectedUnits, assetInputs.Count));
            }

            for (int unitIndex = 0; unitIndex < assetInputs.Count; unitIndex++)
            {
                AssetInput assetInput = assetInputs[unitIndex];
                string? assetNumber = Normalize(assetInput.AssetNumber);
                string? serialNumber = Normalize(assetInput.SerialNumber);

                if (material.TrackingType == TrackingType.Serial && serialNumber is null)
                {
                    return Result.Failure(
                        WarehouseDocumentErrors.CompleteDraftSerialNumberRequired(lineId, unitIndex));
                }

                if (material.TrackingType == TrackingType.Quantity && serialNumber is not null)
                {
                    return Result.Failure(
                        WarehouseDocumentErrors.CompleteDraftSerialNumberNotAllowed(lineId, unitIndex));
                }

                if (assetNumber is not null)
                {
                    if (takenAssetNumbers.Contains(assetNumber))
                    {
                        return Result.Failure(
                            WarehouseDocumentErrors.CompleteDraftAssetNumberTaken(lineId, unitIndex, assetNumber));
                    }

                    if (!capturedAssetNumbers.Add(assetNumber))
                    {
                        return Result.Failure(
                            WarehouseDocumentErrors.CompleteDraftAssetNumberDuplicate(lineId, unitIndex, assetNumber));
                    }
                }

                Result<DocumentLineAssetInput> inputResult = DocumentLineAssetInput.Create(
                    Guid.NewGuid(), documentId, lineId, unitIndex, assetNumber, serialNumber);

                if (inputResult.IsFailure)
                {
                    return Result.Failure(inputResult.Error);
                }

                capturedInputs.Add(inputResult.Value);
            }
        }

        if (capturedInputs.Count > 0)
        {
            context.DocumentLineAssetInputs.AddRange(capturedInputs);
            await context.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }

    private static string? Normalize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();

        return trimmed.Length == 0 ? null : trimmed;
    }

    private async Task<Result> UpsertDetailsAsync(
        CompleteWarehouseDocumentDraftCommand command,
        Guid documentId,
        int expectedRowVersion,
        CancellationToken cancellationToken) => command.DocumentType switch
    {
        DocumentType.Receiving => await upsertReceivingInfoHandler.Handle(
            new UpsertReceivingInfoCommand(
                documentId,
                command.ReceivingInfo!.SupplierRef,
                command.ReceivingInfo.SupplierInvoiceRef,
                ReceivingType.Supplier,
                expectedRowVersion),
            cancellationToken),
        DocumentType.Issue => await upsertIssueToHandler.Handle(
            new UpsertIssueToCommand(
                documentId,
                command.IssueTo!.RecipientType,
                command.IssueTo.RecipientId,
                command.IssueTo.IssueReason,
                expectedRowVersion),
            cancellationToken),
        DocumentType.Transfer => await upsertTransferInfoHandler.Handle(
            new UpsertTransferInfoCommand(
                documentId,
                command.TransferInfo!.DestinationWarehouseId,
                command.TransferInfo.TransferReason,
                expectedRowVersion),
            cancellationToken),
        DocumentType.Return => await upsertReturnInfoHandler.Handle(
            new UpsertReturnInfoCommand(
                documentId,
                command.ReturnInfo!.OriginalIssueDocumentId,
                command.ReturnInfo.ReturnReason,
                expectedRowVersion),
            cancellationToken),
        DocumentType.Opening => Result.Success(),
        _ => Result.Failure(WarehouseDocumentErrors.CompleteDraftUnsupportedType(command.DocumentType))
    };

    private async Task<int> GetCurrentRowVersionAsync(Guid documentId, CancellationToken cancellationToken) =>
        await context.WarehouseDocuments.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(document => document.RowVersion)
            .SingleAsync(cancellationToken);

    private static Result ValidateDetails(CompleteWarehouseDocumentDraftCommand command)
    {
        bool detailsMatch = command.DocumentType switch
        {
            DocumentType.Receiving => command.ReceivingInfo is not null && command.IssueTo is null &&
                command.TransferInfo is null && command.ReturnInfo is null && command.AdjustmentInfo is null,
            DocumentType.Issue => command.ReceivingInfo is null && command.IssueTo is not null &&
                command.TransferInfo is null && command.ReturnInfo is null && command.AdjustmentInfo is null,
            DocumentType.Transfer => command.ReceivingInfo is null && command.IssueTo is null &&
                command.TransferInfo is not null && command.ReturnInfo is null && command.AdjustmentInfo is null,
            DocumentType.Return => command.ReceivingInfo is null && command.IssueTo is null &&
                command.TransferInfo is null && command.ReturnInfo is not null && command.AdjustmentInfo is null,
            DocumentType.Adjustment => command.AdjustmentInfo is { AdjustmentKind: AdjustmentKind.DirectCorrection } &&
                command.ReceivingInfo is null && command.IssueTo is null && command.TransferInfo is null && command.ReturnInfo is null,
            DocumentType.Opening => command.ReceivingInfo is null && command.IssueTo is null &&
                command.TransferInfo is null && command.ReturnInfo is null && command.AdjustmentInfo is null,
            _ => false
        };

        return detailsMatch
            ? Result.Success()
            : Result.Failure(WarehouseDocumentErrors.CompleteDraftDetailsMismatch(command.DocumentType));
    }

    private static string Canonicalize(CompleteWarehouseDocumentDraftCommand command) => JsonSerializer.Serialize(new
    {
        command.WarehouseId, command.DocumentType, command.Lines, command.ReceivingInfo,
        command.IssueTo, command.TransferInfo, command.ReturnInfo, command.AdjustmentInfo,
        command.OpeningAsOfDate
    });
}
