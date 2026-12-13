using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.WarehouseDocuments;
using Application.InventoryAdjustments.CreateFromCount;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.UnitsOfMeasure;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.InventoryAdjustments;

public sealed class CreateAdjustmentFromCountCommandHandlerTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_Should_CreateAdjustmentFromClosedCountVariance()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Domain", "DOM"));
        context.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, "Category", "CAT"));
        context.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, "Family", "FAM"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, "Piece", "pc", "Count"));
        context.Materials.Add(Material.Create(
            materialId, familyId, unitId, "Material", null, $"MAT-{materialId:N}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null));

        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), warehouseId, userId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Fixture").Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, materialId, null, 1m).Value;
        line.RecordActual(2m);
        line.SetVarianceReason("Counted two units").IsSuccess.ShouldBeTrue();
        context.InventoryCounts.Add(count);
        context.InventoryCountLines.Add(line);
        await context.SaveChangesAsync();

        count.Start(now).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        count.Complete(now, true).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        count.Close(now, true).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouseId, DocumentType.Adjustment, "ADJ-COUNT-1");
        IWarehouseDocumentDraftFactory draftFactory = Substitute.For<IWarehouseDocumentDraftFactory>();
        draftFactory.CreateAsync(warehouseId, DocumentType.Adjustment, Arg.Any<CancellationToken>())
            .Returns(document);

        var handler = new CreateAdjustmentFromCountCommandHandler(
            context,
            CreateUserContext(userId),
            CreateAuthorization(),
            draftFactory,
            Substitute.For<IDatabaseExceptionClassifier>(),
            CreatePassthroughTransaction());

        // Act
        Result<Guid> result = await handler.Handle(new CreateAdjustmentFromCountCommand(count.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(document.Id);
        InventoryAdjustment adjustment = await context.InventoryAdjustments.SingleAsync();
        adjustment.Id.ShouldBe(document.Id);
        adjustment.CountId.ShouldBe(count.Id);
        adjustment.AdjustmentKind.ShouldBe(AdjustmentKind.CountVariance);
        DocumentLine documentLine = await context.DocumentLines.SingleAsync();
        documentLine.Quantity.ShouldBe(1m);
        documentLine.BaseQuantity.ShouldBe(1m);
        AdjustmentLine adjustmentLine = await context.AdjustmentLines.SingleAsync();
        adjustmentLine.Difference.ShouldBe(1m);
    }

    [Fact]
    public async Task Handle_ShouldPropagateIdentityRequired_WhenDraftHasEmptyId()
    {
        // Arrange: same closed-count-with-variance fixture as the success case, but the
        // draft factory hands back a document whose Id is Guid.Empty, so
        // InventoryAdjustment.Create fails with IdentityRequired (Batch D guard).
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Domain", "DOM"));
        context.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, "Category", "CAT"));
        context.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, "Family", "FAM"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, "Piece", "pc", "Count"));
        context.Materials.Add(Material.Create(
            materialId, familyId, unitId, "Material", null, $"MAT-{materialId:N}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null));

        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), warehouseId, userId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Fixture").Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, materialId, null, 1m).Value;
        line.RecordActual(2m);
        line.SetVarianceReason("Counted two units").IsSuccess.ShouldBeTrue();
        context.InventoryCounts.Add(count);
        context.InventoryCountLines.Add(line);
        await context.SaveChangesAsync();

        count.Start(now).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        count.Complete(now, true).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        count.Close(now, true).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        var document = WarehouseDocument.CreateDraft(
            Guid.Empty, warehouseId, DocumentType.Adjustment, "ADJ-COUNT-EMPTY");
        IWarehouseDocumentDraftFactory draftFactory = Substitute.For<IWarehouseDocumentDraftFactory>();
        draftFactory.CreateAsync(warehouseId, DocumentType.Adjustment, Arg.Any<CancellationToken>())
            .Returns(document);

        var handler = new CreateAdjustmentFromCountCommandHandler(
            context,
            CreateUserContext(userId),
            CreateAuthorization(),
            draftFactory,
            Substitute.For<IDatabaseExceptionClassifier>(),
            CreatePassthroughTransaction());

        // Act
        Result<Guid> result = await handler.Handle(new CreateAdjustmentFromCountCommand(count.Id), CancellationToken.None);

        // Assert: IdentityRequired propagates and nothing is persisted.
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryAdjustmentErrors.IdentityRequired);
        (await context.InventoryAdjustments.AnyAsync()).ShouldBeFalse();
        (await context.WarehouseDocuments.AnyAsync()).ShouldBeFalse();
        (await context.DocumentLines.AnyAsync()).ShouldBeFalse();
    }

    private static IUserContext CreateUserContext(Guid userId)
    {
        IUserContext context = Substitute.For<IUserContext>();
        context.UserId.Returns(userId);
        return context;
    }

    private static IScopeAuthorizationService CreateAuthorization()
    {
        IScopeAuthorizationService service = Substitute.For<IScopeAuthorizationService>();
        service.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        service.CanAccessWarehouseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return service;
    }
}
