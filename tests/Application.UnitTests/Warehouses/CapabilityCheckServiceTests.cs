using Application.Abstractions.Warehouses;
using Application.UnitTests.Abstractions;
using Application.Warehouses;
using Domain.Common;
using Domain.WarehouseCapabilityOperations;
using Domain.Warehouses;
using Infrastructure.Warehouses;
using Microsoft.Extensions.Options;
using SharedKernel;
using Shouldly;
using Xunit;

namespace Application.UnitTests.Warehouses;

/// <summary>
/// Regression tests for BE-INF-BUG-009: an empty material-domain list must not
/// skip warehouse validation in <see cref="CapabilityCheckService"/>.
/// </summary>
public sealed class CapabilityCheckServiceTests : BaseHandlerTest
{
    [Fact]
    public async Task EnsureDomainCapabilitiesActive_ShouldRejectMissingWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        CapabilityCheckService service = CreateService(context);
        var warehouseId = Guid.NewGuid();

        Result result = await service.EnsureDomainCapabilitiesActiveAsync(
            warehouseId, [], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.NotFound");
    }

    [Fact]
    public async Task EnsureDomainCapabilitiesActive_ShouldRejectInactiveWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: true, Status.Inactive));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context);

        Result result = await service.EnsureDomainCapabilitiesActiveAsync(
            warehouseId, [], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.Inactive");
    }

    [Fact]
    public async Task EnsureDomainCapabilitiesActive_ShouldAllowActiveWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: true, Status.Active));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context);

        Result result = await service.EnsureDomainCapabilitiesActiveAsync(
            warehouseId, [], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task EnsureAllowedBatch_ShouldRejectMissingWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        CapabilityCheckService service = CreateService(context);
        var warehouseId = Guid.NewGuid();

        Result result = await service.EnsureAllowedBatchAsync(
            warehouseId, [], OperationType.Receiving, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.NotFound");
    }

    [Fact]
    public async Task EnsureAllowedBatch_ShouldRejectInactiveWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: true, Status.Inactive));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context);

        Result result = await service.EnsureAllowedBatchAsync(
            warehouseId, [], OperationType.Receiving, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.Inactive");
    }

    [Fact]
    public async Task EnsureAllowedBatch_ShouldRejectWarehouseThatCannotHoldStock_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: false, Status.Active));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context, useOperationCapabilities: false);

        Result result = await service.EnsureAllowedBatchAsync(
            warehouseId, [], OperationType.Receiving, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.CannotHoldStock");
    }

    [Fact]
    public async Task EnsureAllowedBatch_ShouldAllowActiveWarehouseThatCannotHoldStock_WhenDomainsEmpty_AndOperationCapabilitiesEnabled()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: false, Status.Active));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context, useOperationCapabilities: true);

        Result result = await service.EnsureAllowedBatchAsync(
            warehouseId, [], OperationType.Receiving, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task EnsureAllowedBatch_ShouldAllowActiveWarehouse_WhenDomainsEmpty()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: true, Status.Active));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context);

        Result result = await service.EnsureAllowedBatchAsync(
            warehouseId, [], OperationType.Receiving, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task EnsureDomainCapabilitiesActive_ShouldStillRejectMissingDomain_ForActiveWarehouse()
    {
        using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(CreateWarehouse(warehouseId, canHoldStock: true, Status.Active));
        await context.SaveChangesAsync();
        CapabilityCheckService service = CreateService(context);

        Result result = await service.EnsureDomainCapabilitiesActiveAsync(
            warehouseId, [Guid.NewGuid()], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("WarehouseCapabilities.MaterialDomainNotFound");
    }

    private static CapabilityCheckService CreateService(
        TestDbContext context, bool useOperationCapabilities = false) =>
        new(context, Options.Create(new WarehouseCapabilityMigrationOptions
        {
            UseOperationCapabilities = useOperationCapabilities
        }));

    private static Warehouse CreateWarehouse(Guid warehouseId, bool canHoldStock, Status status)
    {
        var warehouse = Warehouse.Create(
            warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", canHoldStock);
        warehouse.SetStatus(status);
        return warehouse;
    }
}
