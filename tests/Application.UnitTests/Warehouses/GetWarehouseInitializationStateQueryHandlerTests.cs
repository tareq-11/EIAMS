using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.UnitTests.Abstractions;
using Application.Warehouses.GetInitializationState;
using Domain.Common;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using Shouldly;
using Xunit;

namespace Application.UnitTests.Warehouses;

/// <summary>
/// Tests for <see cref="GetWarehouseInitializationStateQueryHandler"/> (D-OPEN-02, PRD §6.2, §6.4, §6.10).
/// </summary>
public sealed class GetWarehouseInitializationStateQueryHandlerTests
{
    private readonly IUserContext _userContext = Substitute.For<IUserContext>();
    private readonly IScopeAuthorizationService _scopeAuthorizationService = Substitute.For<IScopeAuthorizationService>();

    [Fact]
    public async Task Handle_Should_ReturnNotFound_WhenWarehouseDoesNotExist()
    {
        _userContext.UserId.Returns(Guid.NewGuid());

        using TestDbContext context = CreateDbContext();
        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(Guid.NewGuid());

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnForbidden_WhenUserLacksWarehouseViewPermission()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(false);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.Forbidden");
    }

    [Fact]
    public async Task Handle_Should_ReturnNotInitialized_WhenNoStateRowAndNoOpeningMovements()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(WarehouseInitializationStateStatuses.NotInitialized);
        result.Value.WarehouseId.ShouldBe(warehouseId);
        result.Value.SourceDocumentId.ShouldBeNull();
        result.Value.AsOfDate.ShouldBeNull();
        result.Value.IsZeroStock.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_ReturnInitialized_WhenStateRowExists()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceDocumentId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        context.WarehouseInitializationStates.Add(
            WarehouseInitializationState.RecordInitial(
                warehouseId, sourceDocumentId, asOfDate, isZeroStock: false,
                new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc), userId));
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(WarehouseInitializationStateStatuses.Initialized);
        result.Value.SourceDocumentId.ShouldBe(sourceDocumentId);
        result.Value.AsOfDate.ShouldBe(asOfDate);
        result.Value.IsZeroStock.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_ReturnZeroStock_WhenZeroStockStateRowExists()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        context.WarehouseInitializationStates.Add(
            WarehouseInitializationState.RecordZeroStock(
                warehouseId, asOfDate, new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc), userId));
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(WarehouseInitializationStateStatuses.ZeroStock);
        result.Value.SourceDocumentId.ShouldBeNull();
        result.Value.IsZeroStock.ShouldBeTrue();
        result.Value.AsOfDate.ShouldBe(asOfDate);
    }

    [Fact]
    public async Task Handle_Should_ReturnReversed_WhenStateRowIsReversed()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceDocumentId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        var state = WarehouseInitializationState.RecordInitial(
            warehouseId, sourceDocumentId, asOfDate, isZeroStock: false,
            new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc), userId);
        state.MarkReversed(new DateTime(2026, 2, 1, 12, 0, 0, DateTimeKind.Utc), userId);
        context.WarehouseInitializationStates.Add(state);
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(WarehouseInitializationStateStatuses.Reversed);
        result.Value.SourceDocumentId.ShouldBe(sourceDocumentId);
        result.Value.ReversedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_Should_FallBackToInitialized_WhenLegacyWarehouseHasOpeningMovementsButNoStateRow()
    {
        // Backwards-compat: a warehouse whose Opening was posted before this endpoint
        // existed has no WarehouseInitializationState row but does have positive Opening
        // stock movements. The read must surface Initialized so the UI badge is truthful
        // rather than mistakenly inviting a duplicate initialization.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId, PermissionCodes.Warehouses.View, ScopeType.Warehouse, warehouseId, Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        Result<StockMovement> movement = StockMovement.Create(
            Guid.NewGuid(), warehouseId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            MovementType.Opening, 5m, userId, new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        context.StockMovements.Add(movement.Value);
        await context.SaveChangesAsync();

        var handler = new GetWarehouseInitializationStateQueryHandler(context, _userContext, _scopeAuthorizationService);
        var query = new GetWarehouseInitializationStateQuery(warehouseId);

        Result<WarehouseInitializationStateResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(WarehouseInitializationStateStatuses.Initialized);
    }

    private static TestDbContext CreateDbContext()
    {
        DbContextOptions<TestDbContext> options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestDbContext(options);
    }
}
