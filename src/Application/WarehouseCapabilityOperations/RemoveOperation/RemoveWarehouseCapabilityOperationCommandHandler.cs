using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseCapabilityOperations.RemoveOperation;

internal sealed class RemoveWarehouseCapabilityOperationCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<RemoveWarehouseCapabilityOperationCommand>
{
    public Task<Result> Handle(
        RemoveWarehouseCapabilityOperationCommand command,
        CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => HandleInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> HandleInTransactionAsync(
        RemoveWarehouseCapabilityOperationCommand command,
        CancellationToken cancellationToken)
    {
        Guid? warehouseId = await context.WarehouseCapabilities.AsNoTracking()
            .Where(item => item.Id == command.CapabilityId)
            .Select(item => (Guid?)item.WarehouseId)
            .SingleOrDefaultAsync(cancellationToken);
        if (warehouseId is null)
        {
            return Result.Failure(WarehouseCapabilityErrors.NotFound(command.CapabilityId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.WarehouseCapabilities.Manage,
            ScopeType.Warehouse,
            warehouseId.Value,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure(WarehouseCapabilityOperationErrors.Forbidden);
        }

        await warehouseOperationLock.AcquireAsync([warehouseId.Value], cancellationToken);

        WarehouseCapability? capability = await context.WarehouseCapabilities
            .SingleOrDefaultAsync(item => item.Id == command.CapabilityId, cancellationToken);
        if (capability is null)
        {
            return Result.Failure(WarehouseCapabilityErrors.NotFound(command.CapabilityId));
        }

        if (capability.Status != Status.Active)
        {
            return Result.Failure(
                WarehouseCapabilityOperationErrors.CapabilityInactive(command.CapabilityId));
        }

        WarehouseCapabilityOperation? operation = await context.WarehouseCapabilityOperations
            .SingleOrDefaultAsync(
                o => o.CapabilityId == command.CapabilityId && o.OperationType == command.OperationType,
                cancellationToken);

        if (operation is null)
        {
            return Result.Failure(
                WarehouseCapabilityOperationErrors.OperationNotGranted(command.CapabilityId, command.OperationType));
        }

        operation.MarkAsRemoved();
        context.WarehouseCapabilityOperations.Remove(operation);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(WarehouseCapabilityOperationErrors.OperationNotGranted(
                command.CapabilityId,
                command.OperationType));
        }

        return Result.Success();
    }
}
