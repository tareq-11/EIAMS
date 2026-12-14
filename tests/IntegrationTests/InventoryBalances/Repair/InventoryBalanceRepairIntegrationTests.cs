using System.Globalization;
using Application.Abstractions.Audit;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Ledger;
using Application.Abstractions.Posting;
using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.Repair;
using Domain.AuditLogs;
using Domain.Common;
using Domain.InventoryBalances;
using Domain.WarehouseDocuments;
using Infrastructure.Database;
using Infrastructure.Ledger.Repair;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.InventoryBalances.Repair;

[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryBalanceRepairIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryBalanceRepairIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task RepairAsync_RepairsOnlySelectedMismatch_AuditsActorReasonAndBeforeAfter_AndNeverWritesLedger()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        Guid[] movementsBefore;
        int expectedRowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances SET quantity = {900m}
                WHERE warehouse_id = {seed.WarehouseId} AND material_id = {seed.NormalMaterialId}
                """);
            var orphan = InventoryBalance.CreateZero(
                Guid.NewGuid(), seed.WarehouseId, seed.AssetMaterialId, DateTime.UtcNow);
            orphan.SetQuantity(12m, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
            context.InventoryBalances.Add(orphan);
            await context.SaveChangesAsync();
            expectedRowVersion = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.RowVersion)
                .SingleAsync();
            movementsBefore = await context.StockMovements.AsNoTracking()
                .Select(movement => movement.Id)
                .OrderBy(id => id)
                .ToArrayAsync();
        }

        var operationId = Guid.NewGuid();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            IAuditOperationContextAccessor audit = scope.ServiceProvider.GetRequiredService<IAuditOperationContextAccessor>();
            using IDisposable auditScope = audit.BeginScope(new AuditOperationDescriptor(
                operationId, null, seed.ManagerUserId, null, "RepairInventoryBalances", AuditOperationKind.Http));
            InventoryBalanceRepairer repairer = CreateRepairer(scope);
            Result<InventoryBalanceRepairResult> result = await repairer.RepairAsync(
                new InventoryBalanceRepairRequest(
                    seed.ManagerUserId,
                    [new InventoryBalanceRepairItem(
                        seed.WarehouseId, seed.NormalMaterialId, InventoryBalanceMismatchKind.Drifted,
                        900m, expectedRowVersion, 10m)],
                    "  Correct cache from ledger  ",
                    true));

            result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
            result.Value.Items.Count.ShouldBe(1);
            result.Value.Items[0].BeforeQuantity.ShouldBe(900m);
            result.Value.Items[0].AfterQuantity.ShouldBe(10m);
        }

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        (await verificationContext.InventoryBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == seed.WarehouseId && balance.MaterialId == seed.NormalMaterialId))
            .Quantity.ShouldBe(10m);
        InventoryBalance untouchedOrphan = await verificationContext.InventoryBalances.AsNoTracking()
            .SingleAsync(balance => balance.WarehouseId == seed.WarehouseId &&
                balance.MaterialId == seed.AssetMaterialId);
        untouchedOrphan.Quantity.ShouldBe(12m);
        (await verificationContext.StockMovements.AsNoTracking().Select(movement => movement.Id)
            .OrderBy(id => id).ToArrayAsync()).ShouldBe(movementsBefore);
        Guid repairedBalanceId = await verificationContext.InventoryBalances.AsNoTracking()
            .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                balance.MaterialId == seed.NormalMaterialId)
            .Select(balance => balance.Id)
            .SingleAsync();
        AuditLog auditLog = await verificationContext.AuditLogs.AsNoTracking()
            .SingleAsync(log => log.OperationId == operationId && log.EntityId == repairedBalanceId &&
                log.Summary != null);
        auditLog.UserId.ShouldBe(seed.ManagerUserId);
        auditLog.Action.ShouldBe("Update");
        string summary = auditLog.Summary!;
        summary.ShouldContain("Correct cache from ledger");
        summary.ShouldContain("900");
        summary.ShouldContain("10");
        AuditLogEntry quantityAudit = await verificationContext.AuditLogEntries.AsNoTracking()
            .Where(entry =>
            verificationContext.AuditLogs.Any(log => log.Id == entry.AuditLogId &&
                log.OperationId == operationId && log.EntityId == repairedBalanceId) &&
            entry.FieldName == "quantity")
            .SingleAsync();
        decimal.Parse(quantityAudit.OldValue!, CultureInfo.InvariantCulture).ShouldBe(900m);
        decimal.Parse(quantityAudit.NewValue!, CultureInfo.InvariantCulture).ShouldBe(10m);
    }

    [Fact]
    public async Task RepairAsync_PostingAfterPreviewMakesWholeBatchStaleWithoutAudit()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        var operationId = Guid.NewGuid();
        int currentRowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances SET quantity = {900m}
                WHERE warehouse_id = {seed.WarehouseId} AND material_id = {seed.NormalMaterialId}
                """);
            var orphan = InventoryBalance.CreateZero(
                Guid.NewGuid(), seed.WarehouseId, seed.AssetMaterialId, DateTime.UtcNow);
            orphan.SetQuantity(12m, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
            context.InventoryBalances.Add(orphan);
            await context.SaveChangesAsync();
            currentRowVersion = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.RowVersion)
                .SingleAsync();
        }
        // Posting on the selected key after preview changes both the ledger sum and cache
        // concurrency token. The stale repair must detect the new authoritative sum.
        await ReceiveAsync(seed, 2m);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            IAuditOperationContextAccessor audit = scope.ServiceProvider.GetRequiredService<IAuditOperationContextAccessor>();
            using IDisposable auditScope = audit.BeginScope(new AuditOperationDescriptor(
                operationId, null, seed.ManagerUserId, null, "RepairInventoryBalances", AuditOperationKind.Http));
            InventoryBalanceRepairer repairer = CreateRepairer(scope);
            Result<InventoryBalanceRepairResult> result = await repairer.RepairAsync(
                new InventoryBalanceRepairRequest(
                    seed.ManagerUserId,
                    [
                        new InventoryBalanceRepairItem(
                            seed.WarehouseId, seed.NormalMaterialId, InventoryBalanceMismatchKind.Drifted,
                            900m, currentRowVersion, 10m),
                        new InventoryBalanceRepairItem(
                            seed.WarehouseId, seed.AssetMaterialId, InventoryBalanceMismatchKind.OrphanCacheRow,
                            11m, 2, 0m)
                    ],
                    "stale batch",
                    true));
            result.IsFailure.ShouldBeTrue();
            result.Error.Code.ShouldBe("InventoryBalances.Repair.StalePreview");
        }

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        (await verificationContext.InventoryBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == seed.WarehouseId && balance.MaterialId == seed.NormalMaterialId))
            .Quantity.ShouldBe(12m);
        (await verificationContext.InventoryBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == seed.WarehouseId && balance.MaterialId == seed.AssetMaterialId))
            .Quantity.ShouldBe(12m);
        (await verificationContext.AuditLogs.CountAsync(log => log.OperationId == operationId)).ShouldBe(0);
        (await verificationContext.StockMovements.AsNoTracking()
            .Where(movement => movement.WarehouseId == seed.WarehouseId &&
                movement.MaterialId == seed.NormalMaterialId)
            .SumAsync(movement => movement.QuantityDelta)).ShouldBe(12m);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RepairAsync_RequiresRepairPermissionAndWarehouseScope(
        bool hasPermission,
        bool inScope)
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        int rowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances SET quantity = {900m}
                WHERE warehouse_id = {seed.WarehouseId} AND material_id = {seed.NormalMaterialId}
                """);
            rowVersion = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.RowVersion)
                .SingleAsync();
        }

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            InventoryBalanceRepairer repairer = CreateRepairer(scope, hasPermission, inScope);
            Result<InventoryBalanceRepairResult> result = await repairer.RepairAsync(
                new InventoryBalanceRepairRequest(
                    seed.ManagerUserId,
                    [new InventoryBalanceRepairItem(seed.WarehouseId, seed.NormalMaterialId,
                        InventoryBalanceMismatchKind.Drifted, 900m, rowVersion, 10m)],
                    "must be denied",
                    true));
            result.IsFailure.ShouldBeTrue();
            result.Error.Code.ShouldBe("InventoryBalances.Forbidden");
        }

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        (await verificationContext.InventoryBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == seed.WarehouseId && balance.MaterialId == seed.NormalMaterialId))
            .Quantity.ShouldBe(900m);
    }

    [Fact]
    public async Task RepairAsync_ConcurrentPostingAndRepairFinishWithLedgerParity()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        int rowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances SET quantity = {900m}
                WHERE warehouse_id = {seed.WarehouseId} AND material_id = {seed.NormalMaterialId}
                """);
            rowVersion = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.RowVersion)
                .SingleAsync();
        }

        var operationId = Guid.NewGuid();
        Task<Result<InventoryBalanceRepairResult>> repairTask =
            RepairWithAuditScopeAsync(seed, operationId, rowVersion);
        Task postingTask = ReceiveAsync(seed, 2m);
        await Task.WhenAll(repairTask, postingTask).WaitAsync(TimeSpan.FromSeconds(30));

        Result<InventoryBalanceRepairResult> repair = await repairTask;
        (repair.IsSuccess || repair.Error.Code == "InventoryBalances.Repair.StalePreview").ShouldBeTrue();
        decimal ledgerTotal;
        decimal cachedQuantity;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            ledgerTotal = await context.StockMovements.AsNoTracking()
                .Where(movement => movement.WarehouseId == seed.WarehouseId &&
                    movement.MaterialId == seed.NormalMaterialId)
                .SumAsync(movement => movement.QuantityDelta);
            cachedQuantity = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.Quantity)
                .SingleAsync();
        }
        ledgerTotal.ShouldBe(12m);
        cachedQuantity.ShouldBe(ledgerTotal);
    }

    [Fact]
    public async Task RepairAsync_ForcedPostSaveRollbackRollsBackBalanceAndAuditTogether()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        int rowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances SET quantity = {900m}
                WHERE warehouse_id = {seed.WarehouseId} AND material_id = {seed.NormalMaterialId}
                """);
            rowVersion = await context.InventoryBalances.AsNoTracking()
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .Select(balance => balance.RowVersion)
                .SingleAsync();
        }

        var operationId = Guid.NewGuid();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            IAuditOperationContextAccessor audit = scope.ServiceProvider
                .GetRequiredService<IAuditOperationContextAccessor>();
            using IDisposable auditScope = audit.BeginScope(new AuditOperationDescriptor(
                operationId, null, seed.ManagerUserId, null, "RepairInventoryBalances", AuditOperationKind.Http));
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            InventoryBalanceRepairer repairer = CreateRepairer(
                scope,
                transaction: new RollbackAfterSuccessfulActionTransaction(context));
            Result<InventoryBalanceRepairResult> result = await repairer.RepairAsync(
                new InventoryBalanceRepairRequest(
                    seed.ManagerUserId,
                    [new InventoryBalanceRepairItem(seed.WarehouseId, seed.NormalMaterialId,
                        InventoryBalanceMismatchKind.Drifted, 900m, rowVersion, 10m)],
                    "atomic rollback",
                    true));
            result.IsFailure.ShouldBeTrue();
            result.Error.Code.ShouldBe("InventoryBalances.Repair.TestRollback");
        }

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        (await verificationContext.InventoryBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == seed.WarehouseId && balance.MaterialId == seed.NormalMaterialId))
            .Quantity.ShouldBe(900m);
        (await verificationContext.AuditLogs.CountAsync(log => log.OperationId == operationId)).ShouldBe(0);
    }

    private async Task<Result<InventoryBalanceRepairResult>> RepairWithAuditScopeAsync(
        RegressionSeedData seed,
        Guid operationId,
        int rowVersion)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IAuditOperationContextAccessor audit = scope.ServiceProvider
            .GetRequiredService<IAuditOperationContextAccessor>();
        using IDisposable auditScope = audit.BeginScope(new AuditOperationDescriptor(
            operationId, null, seed.ManagerUserId, null, "RepairInventoryBalances", AuditOperationKind.Http));
        return await CreateRepairer(scope).RepairAsync(
            new InventoryBalanceRepairRequest(
                seed.ManagerUserId,
                [new InventoryBalanceRepairItem(seed.WarehouseId, seed.NormalMaterialId,
                    InventoryBalanceMismatchKind.Drifted, 900m, rowVersion, 10m)],
                "concurrent repair",
                true));
    }

    private InventoryBalanceRepairer CreateRepairer(
        AsyncServiceScope scope,
        bool hasPermission = true,
        bool inScope = true,
        IApplicationTransaction? transaction = null)
    {
        IServiceProvider services = scope.ServiceProvider;
        return new InventoryBalanceRepairer(
            services.GetRequiredService<ApplicationDbContext>(),
            transaction ?? services.GetRequiredService<IApplicationTransaction>(),
            services.GetRequiredService<IInventoryKeyLock>(),
            new AllowRepairAuthorization(hasPermission, inScope),
            services.GetRequiredService<IAuditOperationContextAccessor>(),
            services.GetRequiredService<IDateTimeProvider>());
    }

    private async Task ReceiveAsync(RegressionSeedData seed, decimal quantity)
    {
        WarehouseDocument receiving = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [(seed.NormalMaterialId, DocumentLineType.Normal, quantity)]);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator posting = scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> result = await posting.PostAsync(
            receiving.Id, receiving.RowVersion, seed.ManagerUserId, CancellationToken.None);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
    }

    private sealed class AllowRepairAuthorization(bool hasPermission, bool inScope) : IScopeAuthorizationService
    {
        public Task<UserAuthorizationAssignment?> GetUserAssignmentAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<UserAuthorizationAssignment?>(null);
        public Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken cancellationToken) =>
            Task.FromResult(hasPermission && permission == "inventory.balance.repair");
        public Task<bool> HasPermissionInScopeAsync(Guid userId, string permission, ScopeType scopeType, Guid? scopeId,
            CancellationToken cancellationToken) => Task.FromResult(inScope && permission == "inventory.balance.repair" &&
                scopeType == ScopeType.Warehouse && scopeId.HasValue);
        public Task<CatalogReadScope?> GetCatalogReadScopeAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<CatalogReadScope?>(null);
        public Task<WarehousePermissionScope> GetWarehousePermissionScopeAsync(Guid userId, string permission,
            CancellationToken cancellationToken) =>
            Task.FromResult(new WarehousePermissionScope(false, new HashSet<Guid>()));
        public Task<SitePermissionScope> GetSitePermissionScopeAsync(Guid userId, string permission,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SitePermissionScope(false, new HashSet<Guid>()));
        public Task<OrganizationalUnitPermissionScope> GetOrganizationalUnitPermissionScopeAsync(Guid userId,
            string permission, CancellationToken cancellationToken) =>
            Task.FromResult(new OrganizationalUnitPermissionScope(false, new HashSet<Guid>()));
        public Task<bool> CanAccessSiteAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<bool> CanAccessOrganizationalUnitAsync(Guid userId, Guid organizationalUnitId,
            CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> CanAccessWarehouseAsync(Guid userId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<bool> CanAccessPartyAsync(Guid userId, PartyType partyType, Guid partyId,
            CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<PartyAccessScope> GetPartyAccessScopeAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new PartyAccessScope(false, false, new HashSet<Guid>(), new HashSet<Guid>()));
    }

    private sealed class RollbackAfterSuccessfulActionTransaction(ApplicationDbContext context)
        : IApplicationTransaction
    {
        public IDisposable JoinNestedTransactions() =>
            throw new NotSupportedException("The test transaction wrapper does not support nested joins.");

        public async Task<Result> ExecuteAsync(
            Func<CancellationToken, Task<Result>> action,
            CancellationToken cancellationToken)
        {
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction dbTransaction =
                await context.Database.BeginTransactionAsync(cancellationToken);
            Result result = await action(cancellationToken);
            await dbTransaction.RollbackAsync(cancellationToken);
            return result.IsFailure
                ? result
                : Result.Failure(Error.Problem("InventoryBalances.Repair.TestRollback", "Forced test rollback."));
        }

        public async Task<Result<TResult>> ExecuteAsync<TResult>(
            Func<CancellationToken, Task<Result<TResult>>> action,
            CancellationToken cancellationToken)
        {
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction dbTransaction =
                await context.Database.BeginTransactionAsync(cancellationToken);
            Result<TResult> result = await action(cancellationToken);
            await dbTransaction.RollbackAsync(cancellationToken);
            return result.IsFailure
                ? result
                : Result.Failure<TResult>(Error.Problem(
                    "InventoryBalances.Repair.TestRollback", "Forced test rollback."));
        }
    }
}
