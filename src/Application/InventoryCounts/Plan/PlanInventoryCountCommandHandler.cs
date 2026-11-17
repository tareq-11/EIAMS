using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.InventoryCounts;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Application.Warehouses;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryCounts.Plan;

internal sealed class PlanInventoryCountCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock,
    IDateTimeProvider dateTimeProvider,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : ICommandHandler<PlanInventoryCountCommand, Guid>
{
    public Task<Result<Guid>> Handle(PlanInventoryCountCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => HandleInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result<Guid>> HandleInTransactionAsync(
        PlanInventoryCountCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.InventoryCounts.Plan, cancellationToken))
        {
            return Result.Failure<Guid>(InventoryCountErrors.Forbidden);
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.InventoryCounts.Plan,
            ScopeType.Warehouse,
            command.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        Warehouse? warehouse = await context.Warehouses
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.WarehouseId, cancellationToken);

        if (warehouse is null)
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        if (warehouse.Status != Status.Active ||
            !migrationOptions.Value.UseOperationCapabilities && !warehouse.CanHoldStock)
        {
            return Result.Failure<Guid>(WarehouseErrors.CannotHoldStock(command.WarehouseId));
        }

        await warehouseOperationLock.AcquireAsync([command.WarehouseId], cancellationToken);

        var countId = Guid.NewGuid();
        Result<InventoryCount> countResult = InventoryCount.Plan(
            countId,
            command.WarehouseId,
            userContext.UserId,
            command.CountType,
            command.ScopeType,
            command.MaterialDomainId,
            command.FreezePolicy,
            dateTimeProvider.UtcNow,
            command.FreezePolicyReason);

        if (countResult.IsFailure)
        {
            return Result.Failure<Guid>(countResult.Error);
        }

        // The scope references must exist before the count is written: an unknown material or
        // domain id would otherwise surface as a foreign-key violation (a 500) at SaveChanges
        // instead of the designed 400.
        if (command.ScopeType == InventoryCountScopeType.SelectedMaterials)
        {
            int knownMaterials = await context.Materials
                .AsNoTracking()
                .CountAsync(item => command.MaterialIds.Contains(item.Id), cancellationToken);
            if (knownMaterials != command.MaterialIds.Distinct().Count())
            {
                return Result.Failure<Guid>(InventoryCountErrors.ScopeReferenceInvalid);
            }
        }
        else if (command.ScopeType == InventoryCountScopeType.MaterialDomain
            && command.MaterialDomainId is { } materialDomainId)
        {
            bool domainExists = await context.MaterialDomains
                .AsNoTracking()
                .AnyAsync(item => item.Id == materialDomainId, cancellationToken);
            if (!domainExists)
            {
                return Result.Failure<Guid>(InventoryCountErrors.ScopeReferenceInvalid);
            }
        }

        context.InventoryCounts.Add(countResult.Value);
        if (command.ScopeType == InventoryCountScopeType.SelectedMaterials)
        {
            context.InventoryCountScopeMaterials.AddRange(command.MaterialIds.Select(materialId =>
                InventoryCountScopeMaterial.Create(Guid.NewGuid(), countId, materialId)));
        }
        await context.SaveChangesAsync(cancellationToken);

        return countId;
    }
}
