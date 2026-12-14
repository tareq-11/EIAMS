using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.GetMismatches;
using Application.InventoryBalances.Repair;
using Domain.Common;
using FluentValidation;
using SharedKernel;

namespace Application.InventoryBalances.RepairBalances;

internal sealed class RepairInventoryBalancesCommandHandler(
    IUserContext userContext,
    IScopeAuthorizationService authorization,
    IInventoryBalanceRepairer repairer)
    : ICommandHandler<RepairInventoryBalancesCommand, InventoryBalanceRepairResult>
{
    public async Task<Result<InventoryBalanceRepairResult>> Handle(
        RepairInventoryBalancesCommand command,
        CancellationToken cancellationToken)
    {
        Guid actorId = userContext.UserId;
        bool canVerify = await authorization.HasPermissionAsync(
            actorId, PermissionCodes.Inventory.BalanceVerify, cancellationToken);
        bool canRepair = await authorization.HasPermissionAsync(
            actorId, PermissionCodes.Inventory.BalanceRepair, cancellationToken);
        if (!canVerify || !canRepair)
        {
            return Result.Failure<InventoryBalanceRepairResult>(InventoryBalanceMismatchErrors.RepairForbidden);
        }

        if (command.Items.Count == 0 ||
            command.Items.Select(item => item.WarehouseId).Distinct().Count() != 1)
        {
            return Result.Failure<InventoryBalanceRepairResult>(InventoryBalanceRepairHandlerErrors.InvalidBatch);
        }

        Guid warehouseId = command.Items[0].WarehouseId;
        bool canVerifyWarehouse = await authorization.HasPermissionInScopeAsync(
            actorId, PermissionCodes.Inventory.BalanceVerify, ScopeType.Warehouse, warehouseId, cancellationToken);
        bool canRepairWarehouse = await authorization.HasPermissionInScopeAsync(
            actorId, PermissionCodes.Inventory.BalanceRepair, ScopeType.Warehouse, warehouseId, cancellationToken);
        if (!canVerifyWarehouse || !canRepairWarehouse)
        {
            // Return the same concealed error for either check; no key or warehouse existence leaks.
            return Result.Failure<InventoryBalanceRepairResult>(InventoryBalanceMismatchErrors.WarehouseNotFound);
        }

        var coreRequest = new InventoryBalanceRepairRequest(
            actorId,
            command.Items.Select(item => new InventoryBalanceRepairItem(
                item.WarehouseId,
                item.MaterialId,
                item.Kind,
                item.ExpectedCachedQuantity,
                item.ExpectedRowVersion,
                item.ExpectedLedgerQuantity)).ToArray(),
            command.Reason,
            command.Confirmed);
        return await repairer.RepairAsync(coreRequest, cancellationToken);
    }
}

public sealed class RepairInventoryBalancesCommandValidator
    : AbstractValidator<RepairInventoryBalancesCommand>
{
    public RepairInventoryBalancesCommandValidator()
    {
        RuleFor(command => command.Items)
            .NotNull()
            .NotEmpty()
            .Must(items => items is not null && items.Count <= InventoryBalanceRepairRequest.MaximumItems)
            .WithMessage("يجب اختيار ما بين عنصر واحد و200 عنصر للإصلاح.");
        RuleFor(command => command.Items)
            .Must(items => items is not null &&
                items.Select(item => (item.WarehouseId, item.MaterialId)).Distinct().Count() == items.Count)
            .WithMessage("لا يجوز تكرار مفتاح المستودع والمادة في دفعة الإصلاح.");
        RuleFor(command => command.Items)
            .Must(items => items is not null && items.Select(item => item.WarehouseId).Distinct().Count() <= 1)
            .WithMessage("يجب أن تقتصر دفعة الإصلاح على مستودع واحد.");
        RuleForEach(command => command.Items).ChildRules(item =>
        {
            item.RuleFor(value => value.WarehouseId).NotEmpty();
            item.RuleFor(value => value.MaterialId).NotEmpty();
            item.RuleFor(value => value.Kind).IsInEnum();
            item.RuleFor(value => value.ExpectedRowVersion)
                .Must((value, rowVersion) => value.ExpectedCachedQuantity is null
                    ? rowVersion is null
                    : rowVersion is > 0)
                .WithMessage("بيانات نسخة الرصيد لا تطابق حالة الصف المعاين.");
        });
        RuleFor(command => command.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason?.Trim()))
            .WithMessage("سبب الإصلاح مطلوب.");
        RuleFor(command => command.Reason)
            .Must(reason => reason is null || reason.Trim().Length <= InventoryBalanceRepairRequest.MaximumReasonLength)
            .WithMessage("يجب ألا يتجاوز سبب الإصلاح 500 حرف.");
        RuleFor(command => command.Confirmed)
            .Equal(true)
            .WithMessage("يجب تأكيد عملية الإصلاح صراحة.");
    }
}

internal static class InventoryBalanceRepairHandlerErrors
{
    public static readonly Error InvalidBatch = Error.Failure(
        "InventoryBalances.Repair.InvalidBatch",
        "يجب اختيار عناصر صحيحة من مستودع واحد فقط.");
}
