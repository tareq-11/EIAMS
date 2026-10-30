using Application.Abstractions.Data;
using Application.Warehouses;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Warehouses;

/// <summary>
/// Fails startup in capability mode if an active legacy-disabled warehouse has
/// active operation grants that would otherwise become newly effective.
/// </summary>
internal sealed class WarehouseCapabilityMigrationPreflight(
    IServiceScopeFactory scopeFactory,
    IOptions<WarehouseCapabilityMigrationOptions> options,
    ILogger<WarehouseCapabilityMigrationPreflight> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.UseOperationCapabilities)
        {
            return;
        }

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IApplicationDbContext context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        int affectedWarehouseCount = await (
                from warehouse in context.Warehouses.AsNoTracking()
                join capability in context.WarehouseCapabilities.AsNoTracking()
                    on warehouse.Id equals capability.WarehouseId
                join operation in context.WarehouseCapabilityOperations.AsNoTracking()
                    on capability.Id equals operation.CapabilityId
                where warehouse.Status == Status.Active &&
                      !warehouse.CanHoldStock &&
                      capability.Status == Status.Active
                select warehouse.Id)
            .Distinct()
            .CountAsync(cancellationToken);

        if (affectedWarehouseCount > 0)
        {
            logger.LogCritical(
                "Capability-mode startup blocked: {AffectedWarehouseCount} active warehouses have active operation grants while CanHoldStock=false. Review scripts/phase2-governorate-and-stock-capability-audit.sql query 3a and resolve through an owner-approved data change before retrying.",
                affectedWarehouseCount);
            throw new InvalidOperationException(
                "Warehouse capability mode cannot start while active CanHoldStock=false warehouses retain active operation grants.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
