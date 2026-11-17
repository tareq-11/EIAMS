using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Messaging;
using Application.Abstractions.Warehouses;
using Application.Warehouses;
using Domain.Common;
using Domain.InventoryCounts;
using Domain.Materials;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.InventoryCounts.ChangeStatus;

internal sealed class ChangeInventoryCountStatusCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IWarehouseOperationLock warehouseOperationLock,
    ICapabilityCheckService capabilityCheckService,
    IDateTimeProvider dateTimeProvider,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : ICommandHandler<ChangeInventoryCountStatusCommand>
{
    public async Task<Result> Handle(ChangeInventoryCountStatusCommand command, CancellationToken cancellationToken)
    {
        Result<bool> result = await transaction.ExecuteAsync(
            async ct =>
            {
                Result inner = await HandleCoreAsync(command, ct);
                return inner.IsFailure ? Result.Failure<bool>(inner.Error) : Result.Success(true);
            },
            cancellationToken);

        return result.IsFailure ? Result.Failure(result.Error) : Result.Success();
    }

    private async Task<Result> HandleCoreAsync(ChangeInventoryCountStatusCommand command, CancellationToken cancellationToken)
    {
        string requiredPermission = command.TargetStatus switch
        {
            InventoryCountStatus.InProgress => PermissionCodes.InventoryCounts.Plan,
            InventoryCountStatus.Completed => PermissionCodes.InventoryCounts.Complete,
            InventoryCountStatus.Closed => PermissionCodes.InventoryCounts.Close,
            // A4 (RESOLUTION-011): aborting is its own permission, separate from close.
            InventoryCountStatus.Aborted => PermissionCodes.InventoryCounts.Abort,
            _ => PermissionCodes.InventoryCounts.Complete
        };

        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, requiredPermission, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.Forbidden);
        }

        InventoryCount? count = await context.InventoryCounts
            .SingleOrDefaultAsync(item => item.Id == command.CountId, cancellationToken);
        if (count is null || !await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId, requiredPermission,
            ScopeType.Warehouse, count.WarehouseId, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.NotFound(command.CountId));
        }

        if (count.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(InventoryCountErrors.RowVersionMismatch(
                count.Id, command.ExpectedRowVersion, count.RowVersion));
        }

        if (command.TargetStatus == InventoryCountStatus.InProgress)
        {
            if (migrationOptions.Value.UseOperationCapabilities)
            {
                Domain.Warehouses.Warehouse? warehouse = await context.Warehouses.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.Id == count.WarehouseId, cancellationToken);
                if (warehouse is null)
                {
                    return Result.Failure(WarehouseErrors.NotFound(count.WarehouseId));
                }
                if (warehouse.Status != Status.Active)
                {
                    return Result.Failure(WarehouseErrors.Inactive(count.WarehouseId));
                }
            }

            // A MaterialDomain-scoped count can have no current balances, so membership rebuild
            // alone would yield an empty domain set and skip Count authorization. Its declared
            // domain is still the count's scope and must be allowed at the moment it starts.
            if (migrationOptions.Value.UseOperationCapabilities &&
                count.ScopeType == InventoryCountScopeType.MaterialDomain &&
                count.ScopeMaterialDomainId is { } domainId)
            {
                Result domainCapability = await capabilityCheckService.EnsureAllowedAsync(
                    count.WarehouseId, domainId, OperationType.Count, cancellationToken);
                if (domainCapability.IsFailure)
                {
                    return domainCapability;
                }
            }
        }

        await warehouseOperationLock.AcquireAsync([count.WarehouseId], cancellationToken);

        int? currentRowVersion = await context.InventoryCounts.AsNoTracking()
            .Where(item => item.Id == count.Id)
            .Select(item => (int?)item.RowVersion)
            .SingleOrDefaultAsync(cancellationToken);
        if (currentRowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(InventoryCountErrors.RowVersionMismatch(
                count.Id, command.ExpectedRowVersion, currentRowVersion));
        }

        if (command.TargetStatus == InventoryCountStatus.InProgress &&
            await context.InventoryCounts.AnyAsync(item => item.WarehouseId == count.WarehouseId &&
                item.Id != count.Id && item.Status == InventoryCountStatus.InProgress, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.AnotherCountInProgress(count.WarehouseId));
        }

        if (command.TargetStatus == InventoryCountStatus.Completed &&
            await context.InventoryCountLines.AnyAsync(item => item.CountId == count.Id && item.ActualQuantity == null, cancellationToken))
        {
            return Result.Failure(InventoryCountErrors.ActualsIncomplete(count.Id));
        }

        // Every variance line must carry its reason before the count is COMPLETED (the
        // lifecycle table in docs/inventory-count/requirement-and-mechanism.md) and again
        // before it is CLOSED: a reason may still be cleared while the count is Completed,
        // so Close keeps the same gate as a safety net. The gate is enforced by the DOMAIN -
        // the handler only reads the fact from the database and hands it over - and it
        // applies to a transition that can actually happen, so a wrong transition keeps
        // reporting the transition error.
        bool varianceReasonsSatisfied = await VarianceReasonsSatisfiedAsync(
            count, command.TargetStatus, cancellationToken);

        if (command.TargetStatus == InventoryCountStatus.InProgress)
        {
            if (count.Status != InventoryCountStatus.Planned)
            {
                return Result.Failure(InventoryCountErrors.InvalidTransition(
                    count.Id, count.Status, command.TargetStatus));
            }

            // Rebuild while still Planned: membership is defined at Start, not when the count
            // was planned. This also replaces snapshots written by older versions at Plan time.
            List<InventoryCountLine> plannedLines = await context.InventoryCountLines
                .Where(line => line.CountId == count.Id)
                .ToListAsync(cancellationToken);
            if (plannedLines.Count > 0)
            {
                context.InventoryCountLines.RemoveRange(plannedLines);
                await context.SaveChangesAsync(cancellationToken);
            }

            Result<IReadOnlyCollection<InventoryCountLine>> membership = await BuildMembershipAsync(
                count, cancellationToken);
            if (membership.IsFailure)
            {
                return Result.Failure(membership.Error);
            }

            context.InventoryCountLines.AddRange(membership.Value);
            // Insert while the parent remains Planned. The database trigger takes the parent
            // row lock and rejects membership writes after the transition commits.
            await context.SaveChangesAsync(cancellationToken);
        }

        Result result = command.TargetStatus switch
        {
            InventoryCountStatus.InProgress => count.Start(dateTimeProvider.UtcNow),
            InventoryCountStatus.Completed => count.Complete(dateTimeProvider.UtcNow, varianceReasonsSatisfied),
            InventoryCountStatus.Closed => count.Close(dateTimeProvider.UtcNow, varianceReasonsSatisfied),
            InventoryCountStatus.Aborted => count.Abort(dateTimeProvider.UtcNow, command.Reason!),
            _ => Result.Failure(InventoryCountErrors.InvalidTransition(count.Id, count.Status, command.TargetStatus))
        };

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
        catch (DbUpdateException) when (command.TargetStatus == InventoryCountStatus.InProgress)
        {
            return Result.Failure(InventoryCountErrors.AnotherCountInProgress(count.WarehouseId));
        }
        return Result.Success();
    }

    private async Task<bool> VarianceReasonsSatisfiedAsync(
        InventoryCount count,
        InventoryCountStatus targetStatus,
        CancellationToken cancellationToken)
    {
        bool gateApplies =
            targetStatus == InventoryCountStatus.Completed && count.Status == InventoryCountStatus.InProgress ||
            targetStatus == InventoryCountStatus.Closed && count.Status == InventoryCountStatus.Completed;

        if (!gateApplies)
        {
            return true;
        }

        return !await context.InventoryCountLines.AnyAsync(item => item.CountId == count.Id &&
            item.Difference != 0 && item.VarianceReason == null, cancellationToken);
    }

    private async Task<Result<IReadOnlyCollection<InventoryCountLine>>> BuildMembershipAsync(
        InventoryCount count,
        CancellationToken cancellationToken)
    {
        // A5 (B1): the membership set is every material with a balance row for this warehouse -
        // any quantity, including a cached 0 balance (countable with snapshot 0) - unioned with
        // every material that has an InStock asset here.
        Guid[] heldMaterialIds = (await context.InventoryBalances.AsNoTracking()
                .Where(item => item.WarehouseId == count.WarehouseId)
                .Select(item => item.MaterialId)
                .ToListAsync(cancellationToken))
            .Concat(await context.AssetCurrentStatuses.AsNoTracking()
                .Where(item => item.WarehouseId == count.WarehouseId &&
                    item.CurrentStatus == AssetCurrentStatus.InStock)
                .Select(item => item.MaterialId)
                .ToListAsync(cancellationToken))
            .Distinct()
            .ToArray();

        Guid[] selectedMaterialIds = count.ScopeType == InventoryCountScopeType.SelectedMaterials
            ? await context.InventoryCountScopeMaterials.AsNoTracking()
                .Where(item => item.CountId == count.Id)
                .Select(item => item.MaterialId)
                .ToArrayAsync(cancellationToken)
            : [];

        var materialQuery =
            from material in context.Materials.AsNoTracking()
            join family in context.MaterialFamilies.AsNoTracking() on material.FamilyId equals family.Id
            join category in context.MaterialCategories.AsNoTracking() on family.CategoryId equals category.Id
            select new { Material = material, DomainId = category.MaterialDomainId };

        materialQuery = count.ScopeType switch
        {
            InventoryCountScopeType.MaterialDomain => materialQuery.Where(item =>
                item.DomainId == count.ScopeMaterialDomainId && heldMaterialIds.Contains(item.Material.Id)),
            InventoryCountScopeType.SelectedMaterials => materialQuery.Where(item =>
                selectedMaterialIds.Contains(item.Material.Id)),
            _ => materialQuery.Where(item => heldMaterialIds.Contains(item.Material.Id))
        };

        var materials = await materialQuery.ToListAsync(cancellationToken);
        if (count.ScopeType == InventoryCountScopeType.SelectedMaterials &&
            materials.Count != selectedMaterialIds.Length)
        {
            return Result.Failure<IReadOnlyCollection<InventoryCountLine>>(
                InventoryCountErrors.ScopeReferenceInvalid);
        }

        Result capability = await capabilityCheckService.EnsureAllowedBatchAsync(
            count.WarehouseId,
            materials.Select(item => item.DomainId).Distinct(),
            OperationType.Count,
            cancellationToken);
        if (capability.IsFailure)
        {
            return Result.Failure<IReadOnlyCollection<InventoryCountLine>>(capability.Error);
        }

        Guid[] materialIds = materials.Select(item => item.Material.Id).ToArray();
        Dictionary<Guid, decimal> balances = await context.InventoryBalances.AsNoTracking()
            .Where(item => item.WarehouseId == count.WarehouseId && materialIds.Contains(item.MaterialId))
            .ToDictionaryAsync(item => item.MaterialId, item => item.Quantity, cancellationToken);
        var assets = await context.AssetCurrentStatuses.AsNoTracking()
            .Where(item => item.WarehouseId == count.WarehouseId &&
                materialIds.Contains(item.MaterialId) && item.CurrentStatus == AssetCurrentStatus.InStock)
            .Select(item => new { item.AssetId, item.MaterialId })
            .ToListAsync(cancellationToken);

        var lines = new List<InventoryCountLine>();
        foreach (var item in materials)
        {
            if (item.Material.IsAssetTracked)
            {
                foreach (var asset in assets.Where(asset => asset.MaterialId == item.Material.Id))
                {
                    Result<InventoryCountLine> line = InventoryCountLine.Create(
                        Guid.NewGuid(), count.Id, item.Material.Id, asset.AssetId, 1m);
                    if (line.IsFailure)
                    {
                        return Result.Failure<IReadOnlyCollection<InventoryCountLine>>(line.Error);
                    }

                    lines.Add(line.Value);
                }
            }
            else
            {
                balances.TryGetValue(item.Material.Id, out decimal quantity);
                Result<InventoryCountLine> line = InventoryCountLine.Create(
                    Guid.NewGuid(), count.Id, item.Material.Id, null, quantity);
                if (line.IsFailure)
                {
                    return Result.Failure<IReadOnlyCollection<InventoryCountLine>>(line.Error);
                }

                lines.Add(line.Value);
            }
        }

        return lines.Count == 0
            ? Result.Failure<IReadOnlyCollection<InventoryCountLine>>(InventoryCountErrors.SnapshotEmpty(count.Id))
            : lines;
    }
}
