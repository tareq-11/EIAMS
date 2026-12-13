using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.Opening;
using Domain.Common;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using Shouldly;
using Xunit;

namespace Application.UnitTests.M4;

/// <summary>
/// Tests for <see cref="ZeroStockInitializeWarehouseCommandHandler"/>
/// (PRD §6.10, D-OPEN-02). The command is the only HTTP-fronted way
/// to record a zero-stock initialization; it must:
///   1. refuse Site/Enterprise scope (D-RBAC-02 — <c>document.create</c>
///      is not granted at those scopes);
///   2. refuse when a state row already exists in
///      <see cref="InitializationStatus.Initialized"/>;
///   3. refuse when positive Opening stock movements exist (the
///      fallback to <see cref="OpeningDocumentErrors.AlreadyInitialized"/>
///      covers legacy warehouses that pre-date the state row);
///   4. record the canonical <c>WarehouseInitializationState</c> row
///      with <c>IsZeroStock = true</c> and a non-null <c>AsOfDate</c>
///      on success.
/// </summary>
public sealed class ZeroStockInitializeWarehouseCommandHandlerTests
{
    private readonly IUserContext _userContext = Substitute.For<IUserContext>();
    private readonly IScopeAuthorizationService _scopeAuthorizationService = Substitute.For<IScopeAuthorizationService>();
    private readonly IDateTimeProvider _dateTimeProvider = Substitute.For<IDateTimeProvider>();

    [Fact]
    public async Task Handle_Should_ReturnNotFound_WhenUserLacksDocumentCreateAtWarehouseScope()
    {
        // The caller has document.create globally, but the assignment is
        // not authorized for this warehouse scope; conceal its existence.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(false);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.NotFound");
    }

    [Fact]
    public async Task Handle_Should_RecordZeroStockState_WhenWarehouseHasNoPriorInitialization()
    {
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var asOfDate = new DateOnly(2026, 1, 1);
        var nowUtc = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);

        _userContext.UserId.Returns(userId);
        _userContext.UserIdOrDefault.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(nowUtc);

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, asOfDate);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        // The state row's id is the returned value; re-read it from the
        // context to confirm every invariant the entity enforces.
        WarehouseInitializationState? state = await context.WarehouseInitializationStates
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == result.Value);
        state.ShouldNotBeNull();
        state!.WarehouseId.ShouldBe(warehouseId);
        state.AsOfDate.ShouldBe(asOfDate);
        state.IsZeroStock.ShouldBeTrue();
        state.Status.ShouldBe(InitializationStatus.Initialized);
        state.InitializedBy.ShouldBe(userId);
        state.InitializedAtUtc.ShouldBe(nowUtc);
    }

    [Fact]
    public async Task Handle_Should_ReturnWarehouseAlreadyInitialized_WhenStateRowExists()
    {
        // PRD §6.2: a warehouse can be initialized exactly once. A prior
        // state row in Initialized must block the zero-stock path
        // regardless of who tries it.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var priorAsOfDate = new DateOnly(2025, 1, 1);
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        context.WarehouseInitializationStates.Add(
            WarehouseInitializationState.RecordInitial(
                warehouseId,
                Guid.NewGuid(),
                priorAsOfDate,
                isZeroStock: false,
                new DateTime(2025, 1, 2, 10, 0, 0, DateTimeKind.Utc),
                userId));
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OpeningDocuments.WarehouseAlreadyInitialized");
        // Belt-and-braces: a refused zero-stock init must not leave a
        // duplicate state row behind.
        int stateCount = await context.WarehouseInitializationStates.CountAsync();
        stateCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_Should_ReturnAlreadyInitialized_WhenLegacyOpeningMovementsExist()
    {
        // Belt-and-braces for legacy warehouses that pre-date the state
        // row. Even with no WarehouseInitializationState row, any
        // positive Opening stock movement proves the warehouse was
        // already initialized, so the zero-stock path must refuse.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        Result<StockMovement> movement = StockMovement.Create(
            Guid.NewGuid(), warehouseId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            MovementType.Opening, 5m, userId, new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        context.StockMovements.Add(movement.Value);
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OpeningDocuments.AlreadyInitialized");
        int stateCount = await context.WarehouseInitializationStates.CountAsync();
        stateCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_NotCommitState_WhenStateRowAlreadyExists()
    {
        // Same setup as the already-initialized test, but explicitly
        // asserts the transaction is rolled back / the refused command
        // does not mutate the DB beyond the seed.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        context.WarehouseInitializationStates.Add(
            WarehouseInitializationState.RecordZeroStock(
                warehouseId,
                new DateOnly(2025, 1, 1),
                new DateTime(2025, 1, 2, 10, 0, 0, DateTimeKind.Utc),
                userId));
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        // The pre-existing state row is untouched; no second row is added.
        List<WarehouseInitializationState> all = await context.WarehouseInitializationStates
            .AsNoTracking()
            .ToListAsync();
        all.Count.ShouldBe(1);
        all[0].AsOfDate.ShouldBe(new DateOnly(2025, 1, 1));
    }

    [Fact]
    public async Task Handle_Should_ReturnNotFound_WhenWarehouseDoesNotExist()
    {
        // BE-INF-BUG-001: a scope assignment matching a non-existent warehouse id must
        // surface Warehouses.NotFound, not a raw FK DbUpdateException at insert.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _userContext.UserIdOrDefault.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);

        using TestDbContext context = CreateDbContext();
        // Deliberately no Warehouse row for warehouseId.

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.NotFound");
        (await context.WarehouseInitializationStates.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_ReturnInactive_WhenWarehouseIsInactive()
    {
        // BE-INF-BUG-001: an inactive warehouse cannot be zero-stock initialized.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _userContext.UserIdOrDefault.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));

        using TestDbContext context = CreateDbContext();
        var warehouse = Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true);
        warehouse.SetStatus(Status.Inactive);
        context.Warehouses.Add(warehouse);
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Warehouses.Inactive");
        (await context.WarehouseInitializationStates.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_Should_ReturnWarehouseAlreadyInitialized_WhenStateRowIsReversed()
    {
        // A Reversed state row still occupies the unique warehouse_id index; the
        // disposition check must reject it as a domain error instead of colliding at insert.
        var userId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        _userContext.UserId.Returns(userId);
        _userContext.UserIdOrDefault.Returns(userId);
        _scopeAuthorizationService.HasPermissionAsync(
            userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        _scopeAuthorizationService.HasPermissionInScopeAsync(
            userId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            warehouseId,
            Arg.Any<CancellationToken>())
            .Returns(true);
        _dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc));

        using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(warehouseId, Guid.NewGuid(), "Main", "WH-01", "General", true));
        var reversed = WarehouseInitializationState.RecordInitial(
            warehouseId,
            Guid.NewGuid(),
            new DateOnly(2025, 1, 1),
            isZeroStock: false,
            new DateTime(2025, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            userId);
        reversed.MarkReversed(new DateTime(2025, 2, 1, 10, 0, 0, DateTimeKind.Utc), userId).IsSuccess.ShouldBeTrue();
        context.WarehouseInitializationStates.Add(reversed);
        await context.SaveChangesAsync();

        ZeroStockInitializeWarehouseCommandHandler handler = BuildHandler(context);
        var command = new ZeroStockInitializeWarehouseCommand(warehouseId, new DateOnly(2026, 1, 1));

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OpeningDocuments.WarehouseAlreadyInitialized");
        (await context.WarehouseInitializationStates.CountAsync()).ShouldBe(1);
    }

    private ZeroStockInitializeWarehouseCommandHandler BuildHandler(TestDbContext context)
    {
        // The handler runs the unit of work inside IApplicationTransaction
        // (M3-PLAN §3.2). The in-memory DB has no real transaction, so
        // we just unwrap the delegate — same pattern as
        // PlanInventoryCountCommandHandlerTests.
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(),
                Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<Guid>>>>(0)(
                call.ArgAt<CancellationToken>(1)));

        return new ZeroStockInitializeWarehouseCommandHandler(
            context,
            _userContext,
            _scopeAuthorizationService,
            _dateTimeProvider,
            transaction);
    }

    private static TestDbContext CreateDbContext()
    {
        DbContextOptions<TestDbContext> options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestDbContext(options);
    }
}
