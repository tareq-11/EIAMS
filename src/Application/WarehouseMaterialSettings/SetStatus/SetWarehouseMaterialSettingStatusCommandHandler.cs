using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.Materials;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Application.Warehouses;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseMaterialSettings.SetStatus;

internal sealed class SetWarehouseMaterialSettingStatusCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : ICommandHandler<SetWarehouseMaterialSettingStatusCommand>
{
    public async Task<Result> Handle(
        SetWarehouseMaterialSettingStatusCommand command,
        CancellationToken cancellationToken)
    {
        WarehouseMaterialSetting? setting = await context.WarehouseMaterialSettings
            .SingleOrDefaultAsync(s => s.Id == command.SettingId, cancellationToken);

        if (setting is null)
        {
            return Result.Failure(WarehouseMaterialSettingErrors.NotFound(command.SettingId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.WarehouseMaterialSettings.Manage,
            ScopeType.Warehouse,
            setting.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure(WarehouseMaterialSettingErrors.Forbidden);
        }

        if (command.Status == Status.Active)
        {
            var prerequisites = await (
                    from warehouse in context.Warehouses
                    where warehouse.Id == setting.WarehouseId
                    join material in context.Materials on setting.MaterialId equals material.Id
                    select new { warehouse.CanHoldStock, warehouse.Status, MaterialStatus = material.Status })
                .SingleAsync(cancellationToken);

            if (migrationOptions.Value.UseOperationCapabilities && prerequisites.Status != Status.Active)
            {
                return Result.Failure(WarehouseErrors.Inactive(setting.WarehouseId));
            }

            if (!migrationOptions.Value.UseOperationCapabilities && !prerequisites.CanHoldStock)
            {
                return Result.Failure(
                    WarehouseMaterialSettingErrors.WarehouseCannotHoldStock(setting.WarehouseId));
            }

            if (prerequisites.MaterialStatus != MaterialStatus.Active)
            {
                return Result.Failure(WarehouseMaterialSettingErrors.MaterialNotActive(setting.MaterialId));
            }
        }

        setting.SetStatus(command.Status);

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
