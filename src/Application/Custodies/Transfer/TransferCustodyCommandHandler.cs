using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Recipients;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.CustodyHistories;
using Domain.DurableCustodies;
using Domain.DurableCustodyAllocations;
using Domain.TrackedMaterialUnits;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Custodies.Transfer;

internal sealed class TransferCustodyCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    ICounterpartResolver counterpartResolver,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<TransferCustodyCommand>
{
    public async Task<Result> Handle(TransferCustodyCommand command, CancellationToken cancellationToken)
    {
        Guid? warehouseId = command.SubjectType switch
        {
            CustodySubjectType.Asset => await (
                from custody in context.Custodies.AsNoTracking()
                join document in context.WarehouseDocuments.AsNoTracking()
                    on custody.IssueDocumentId equals document.Id
                where custody.Id == command.CustodyId
                select (Guid?)document.WarehouseId).SingleOrDefaultAsync(cancellationToken),
            CustodySubjectType.TrackedUnit => await context.TrackedMaterialUnits.AsNoTracking()
                .Where(unit => unit.Id == command.CustodyId)
                .Select(unit => (Guid?)unit.WarehouseId)
                .SingleOrDefaultAsync(cancellationToken),
            CustodySubjectType.MaterialQuantity => await context.DurableCustodyAllocations.AsNoTracking()
                .Where(allocation => allocation.Id == command.CustodyId)
                .Select(allocation => (Guid?)allocation.WarehouseId)
                .SingleOrDefaultAsync(cancellationToken),
            _ => null
        };

        bool authorized = warehouseId.HasValue && await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Custodies.Manage,
            ScopeType.Warehouse,
            warehouseId.Value,
            cancellationToken);

        if (!authorized)
        {
            // A resource outside the caller's scope must be indistinguishable from a resource that
            // does not exist, so the scope failure is masked with the very same not-found error the
            // row lookup below answers for a missing id.
            return command.SubjectType switch
            {
                CustodySubjectType.Asset =>
                    Result.Failure(CustodyErrors.NotFound(command.CustodyId)),
                CustodySubjectType.TrackedUnit =>
                    Result.Failure(TrackedMaterialUnitErrors.NotFound(command.CustodyId)),
                CustodySubjectType.MaterialQuantity =>
                    Result.Failure(DurableCustodyAllocationErrors.NotFound(command.CustodyId)),
                _ => Result.Failure(Error.Forbidden(
                    "Custodies.Unauthorized",
                    "لا تملك صلاحية تحويل العهدة."))
            };
        }

        Result<CounterpartResolution> resolutionResult = await counterpartResolver.ValidateForWriteAsync(
            userContext.UserId,
            command.NewHolderType,
            command.NewHolderId,
            command.NewCustodyKind,
            cancellationToken);

        if (resolutionResult.IsFailure)
        {
            // B13: the new holder must not be probeable. A holder outside the caller's scope is
            // answered exactly like a holder that does not exist, so the shared resolver's
            // outside-scope answer is translated into the masked custody error here.
            return Result.Failure(resolutionResult.Error.Code == CounterpartErrors.OutsideScope.Code
                ? CustodyErrors.HolderNotFound(command.NewHolderType, command.NewHolderId)
                : resolutionResult.Error);
        }

        DateTime nowUtc = dateTimeProvider.UtcNow;

        switch (command.SubjectType)
        {
            case CustodySubjectType.Asset:
                Custody? custody = await context.Custodies
                    .SingleOrDefaultAsync(c => c.Id == command.CustodyId, cancellationToken);

                if (custody is null)
                {
                    return Result.Failure(CustodyErrors.NotFound(command.CustodyId));
                }

                if (custody.RowVersion != command.ExpectedRowVersion)
                {
                    return Result.Failure(Error.Conflict(
                        "Custodies.RowVersionMismatch",
                        "تغيرت البيانات من قبل مستخدم آخر. حدّث الصفحة ثم أعد المحاولة."));
                }

                if (custody.Status != CustodyStatus.Active)
                {
                    return Result.Failure(CustodyErrors.NotActive);
                }

                // This closes the previous holder's period; the transfer is not a stock return.
                Result closeResult = custody.Close(null, nowUtc);
                if (closeResult.IsFailure)
                {
                    return closeResult;
                }

                Result<Custody> newCustodyResult = Custody.Open(
                    Guid.NewGuid(),
                    custody.AssetId,
                    command.NewHolderType,
                    command.NewHolderId,
                    command.NewCustodyKind,
                    custody.IssueDocumentId,
                    nowUtc);

                if (newCustodyResult.IsFailure)
                {
                    return Result.Failure(newCustodyResult.Error);
                }

                context.Custodies.Add(newCustodyResult.Value);

                Result<CustodyHistory> historyResult = CustodyHistory.Create(
                    Guid.NewGuid(),
                    custody.Id,
                    CustodyStatus.Active,
                    CustodyStatus.Closed,
                    userContext.UserId,
                    nowUtc,
                    command.Note ?? $"نُقلت إلى {command.NewHolderType} {command.NewHolderId}");

                if (historyResult.IsFailure)
                {
                    return Result.Failure(historyResult.Error);
                }

                context.CustodyHistories.Add(historyResult.Value);
                break;

            case CustodySubjectType.TrackedUnit:
                TrackedMaterialUnit? unit = await context.TrackedMaterialUnits
                    .SingleOrDefaultAsync(u => u.Id == command.CustodyId, cancellationToken);

                if (unit is null)
                {
                    return Result.Failure(TrackedMaterialUnitErrors.NotFound(command.CustodyId));
                }

                if (unit.RowVersion != command.ExpectedRowVersion)
                {
                    return Result.Failure(Error.Conflict(
                        "Custodies.RowVersionMismatch",
                        "تغيرت البيانات من قبل مستخدم آخر. حدّث الصفحة ثم أعد المحاولة."));
                }

                PartyType oldUnitHolderType = unit.HolderType;
                Guid oldUnitHolderId = unit.HolderId;

                Result unitTransferResult = unit.Transfer(
                    command.NewHolderType,
                    command.NewHolderId,
                    command.NewCustodyKind,
                    nowUtc);

                if (unitTransferResult.IsFailure)
                {
                    return unitTransferResult;
                }

                context.DurableCustodyHistories.Add(DurableCustodyHistory.Record(
                    Guid.NewGuid(),
                    CustodySubjectType.TrackedUnit,
                    unit.Id,
                    DurableCustodyAction.Transferred,
                    oldUnitHolderType,
                    oldUnitHolderId,
                    command.NewHolderType,
                    command.NewHolderId,
                    1m,
                    unit.IssueDocumentId,
                    nowUtc,
                    userContext.UserId,
                    command.Note));
                break;

            case CustodySubjectType.MaterialQuantity:
                DurableCustodyAllocation? allocation = await context.DurableCustodyAllocations
                    .SingleOrDefaultAsync(a => a.Id == command.CustodyId, cancellationToken);

                if (allocation is null)
                {
                    return Result.Failure(DurableCustodyAllocationErrors.NotFound(command.CustodyId));
                }

                if (allocation.RowVersion != command.ExpectedRowVersion)
                {
                    return Result.Failure(Error.Conflict(
                        "Custodies.RowVersionMismatch",
                        "تغيرت البيانات من قبل مستخدم آخر. حدّث الصفحة ثم أعد المحاولة."));
                }

                PartyType oldAllocHolderType = allocation.HolderType;
                Guid oldAllocHolderId = allocation.HolderId;

                Result allocTransferResult = allocation.Transfer(
                    command.NewHolderType,
                    command.NewHolderId,
                    command.NewCustodyKind,
                    nowUtc);

                if (allocTransferResult.IsFailure)
                {
                    return allocTransferResult;
                }

                context.DurableCustodyHistories.Add(DurableCustodyHistory.Record(
                    Guid.NewGuid(),
                    CustodySubjectType.MaterialQuantity,
                    allocation.Id,
                    DurableCustodyAction.Transferred,
                    oldAllocHolderType,
                    oldAllocHolderId,
                    command.NewHolderType,
                    command.NewHolderId,
                    allocation.ActiveQuantity,
                    allocation.IssueDocumentId,
                    nowUtc,
                    userContext.UserId,
                    command.Note));
                break;

            default:
                return Result.Failure(Error.Problem("Custodies.InvalidSubjectType", "نوع موضوع العهدة غير صالح."));
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.Conflict(
                "Custodies.ConcurrencyConflict",
                "حدث تعارض تزامن أثناء تحويل العهدة."));
        }

        return Result.Success();
    }
}
