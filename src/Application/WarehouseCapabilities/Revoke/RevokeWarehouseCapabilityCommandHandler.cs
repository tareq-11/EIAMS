using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.WarehouseCapabilities;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseCapabilities.Revoke;

internal sealed class RevokeWarehouseCapabilityCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock)
    : ICommandHandler<RevokeWarehouseCapabilityCommand>
{
    public Task<Result> Handle(RevokeWarehouseCapabilityCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => HandleInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> HandleInTransactionAsync(RevokeWarehouseCapabilityCommand command, CancellationToken cancellationToken)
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
            return Result.Failure(WarehouseCapabilityErrors.Forbidden);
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
            return Result.Failure(WarehouseCapabilityErrors.AlreadyRevoked(command.CapabilityId));
        }

        capability.SetStatus(Status.Inactive);

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
