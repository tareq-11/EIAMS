using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.InventoryCounts;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryCounts.UpdateFreezePolicy;

internal sealed class UpdateFreezePolicyCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<UpdateFreezePolicyCommand>
{
    // The warehouse operation lock is advisory-xact scoped, so the mutation must run inside a
    // transaction exactly like the other count mutations (plan, status change).
    public Task<Result> Handle(UpdateFreezePolicyCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => HandleInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> HandleInTransactionAsync(
        UpdateFreezePolicyCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.InventoryCounts.Plan, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.Forbidden);
        }

        InventoryCount? count = await context.InventoryCounts.SingleOrDefaultAsync(
            item => item.Id == command.CountId, cancellationToken);
        if (count is null || !await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId, PermissionCodes.InventoryCounts.Plan, ScopeType.Warehouse,
            count.WarehouseId, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.NotFound(command.CountId));
        }

        if (count.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(InventoryCountErrors.RowVersionMismatch(
                count.Id, command.ExpectedRowVersion, count.RowVersion));
        }

        await warehouseOperationLock.AcquireAsync([count.WarehouseId], cancellationToken);

        // A2: mutability is a domain rule (Planned only) so a non-HTTP caller cannot bypass it;
        // the handler surfaces the domain validation failure as the operation's result.
        Result result = count.ChangeFreezePolicy(command.FreezePolicy, command.FreezePolicyReason);
        if (result.IsFailure)
        {
            return result;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            int? current = await context.InventoryCounts.AsNoTracking()
                .Where(item => item.Id == count.Id)
                .Select(item => (int?)item.RowVersion)
                .SingleOrDefaultAsync(cancellationToken);
            return Result.Failure(InventoryCountErrors.RowVersionMismatch(
                count.Id, command.ExpectedRowVersion, current));
        }

        return Result.Success();
    }
}
