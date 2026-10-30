using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.InventoryCounts;
using Application.Warehouses;
using Application.InventoryCounts.Plan;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.UnitsOfMeasure;
using Domain.Warehouses;
using SharedKernel;

namespace Application.UnitTests.M7;

public sealed class PlanInventoryCountCommandHandlerTests : BaseHandlerTest
{
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    public async Task Handle_Should_ApplyCapabilityRolloutMode(
        bool useOperationCapabilities,
        bool canHoldStock,
        bool expectedSuccess)
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        context.Warehouses.Add(Warehouse.Create(
            warehouseId, Guid.NewGuid(), "Warehouse", "WH-COUNT", "General", canHoldStock));
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Medical", "MED"));
        context.MaterialCategories.Add(MaterialCategory.Create(
            categoryId, domainId, null, "Category", "CAT"));
        var baseUnitId = Guid.NewGuid();
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(baseUnitId, "Piece", "pc", "Count"));
        context.MaterialFamilies.Add(MaterialFamily.Create(
            familyId, categoryId, "Family", "FAM"));
        context.Materials.Add(Material.Create(
            materialId, familyId, baseUnitId, "مادة", "Material", "MAT-COUNT",
            MaterialKind.Consumable, TrackingType.Quantity, false, null));
        await context.SaveChangesAsync();

        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(),
                Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<Guid>>>>(0)(
                call.ArgAt<CancellationToken>(1)));
        IWarehouseOperationLock warehouseLock = Substitute.For<IWarehouseOperationLock>();
        warehouseLock.AcquireAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(userId);
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(userId, PermissionCodes.InventoryCounts.Plan, Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.HasPermissionInScopeAsync(
                userId, PermissionCodes.InventoryCounts.Plan, ScopeType.Warehouse,
                warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);
        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(DateTime.UtcNow);
        var handler = new PlanInventoryCountCommandHandler(
            context, userContext, authorization, transaction, warehouseLock, dateTimeProvider,
            Microsoft.Extensions.Options.Options.Create(new WarehouseCapabilityMigrationOptions
            {
                UseOperationCapabilities = useOperationCapabilities
            }));
        var command = new PlanInventoryCountCommand(
            warehouseId, InventoryCountType.Cycle, InventoryCountScopeType.SelectedMaterials,
            null, [materialId], FreezePolicy.HardFreeze, "Recall sweep in progress");

        // Act
        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBe(expectedSuccess);
        if (!expectedSuccess)
        {
            result.Error.Code.ShouldBe("Warehouses.CannotHoldStock");
            await warehouseLock.DidNotReceive().AcquireAsync(
                Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
            return;
        }
        context.InventoryCounts.ShouldContain(item => item.Id == result.Value);
        context.InventoryCounts.ShouldContain(item => item.FreezePolicyReason == "Recall sweep in progress");
        context.InventoryCountLines.ShouldBeEmpty();
        context.InventoryCountScopeMaterials.ShouldContain(item =>
            item.CountId == result.Value && item.MaterialId == materialId);
        await warehouseLock.Received(1).AcquireAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { warehouseId })),
            Arg.Any<CancellationToken>());
        await transaction.Received(1).ExecuteAsync(
            Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(),
            Arg.Any<CancellationToken>());
    }
}
