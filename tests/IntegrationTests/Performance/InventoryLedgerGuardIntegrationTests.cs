using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentLines;
using Domain.IssueTos;
using Domain.WarehouseDocuments;
using Infrastructure.Database;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.Performance;

/// <summary>
/// Proves the posting insufficiency guard is decided from the immutable ledger, never from the
/// cached inventory_balances.quantity: the cache may be drifted or missing while the movements are
/// still the source of truth (D-INV-01).
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryLedgerGuardIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryLedgerGuardIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task IssuePost_Should_RejectOverIssue_WhenCachedBalanceExceedsLedger()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);

        // The cache claims 110 while the ledger holds 10.
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            int corrupted = await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.inventory_balances
                SET quantity = {110m}
                WHERE warehouse_id = {seed.WarehouseId}
                  AND material_id = {seed.NormalMaterialId}
                """);
            corrupted.ShouldBe(1);
        }

        WarehouseDocument issue = await CreateSubmittedIssueAsync(seed, 11m);
        Result<PostingOutcome> post = await PostAsync(issue, seed.ManagerUserId);

        post.IsFailure.ShouldBeTrue();
        post.Error.Code.ShouldBe("InventoryBalances.InsufficientQuantity");

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        decimal unchangedCache = await verificationContext.InventoryBalances.AsNoTracking()
            .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                balance.MaterialId == seed.NormalMaterialId)
            .Select(balance => balance.Quantity)
            .SingleAsync();
        unchangedCache.ShouldBe(110m);
        (await verificationContext.StockMovements
            .CountAsync(movement => movement.DocumentId == issue.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task IssuePost_Should_AllowIssue_WhenCachedBalanceRowIsMissingButLedgerHasStock()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            int deleted = await context.InventoryBalances
                .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                    balance.MaterialId == seed.NormalMaterialId)
                .ExecuteDeleteAsync();
            deleted.ShouldBe(1);
        }

        WarehouseDocument issue = await CreateSubmittedIssueAsync(seed, 10m);
        Result<PostingOutcome> post = await PostAsync(issue, seed.ManagerUserId);

        post.IsSuccess.ShouldBeTrue(post.IsFailure ? post.Error.ToString() : null);

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        // The guard allowed the full ledger quantity, so the ledger is now zero and the recreating
        // writer wrote that zero back into a fresh cache row.
        decimal quantity = await verificationContext.InventoryBalances.AsNoTracking()
            .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                balance.MaterialId == seed.NormalMaterialId)
            .Select(balance => balance.Quantity)
            .SingleAsync();
        quantity.ShouldBe(0m);
        decimal ledgerTotal = await verificationContext.StockMovements.AsNoTracking()
            .Where(movement => movement.WarehouseId == seed.WarehouseId &&
                movement.MaterialId == seed.NormalMaterialId)
            .SumAsync(movement => movement.QuantityDelta);
        ledgerTotal.ShouldBe(0m);
    }

    private async Task ReceiveAsync(RegressionSeedData seed, decimal quantity)
    {
        WarehouseDocument receiving = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [(seed.NormalMaterialId, DocumentLineType.Normal, quantity)]);

        Result<PostingOutcome> post = await PostAsync(receiving, seed.ManagerUserId);
        post.IsSuccess.ShouldBeTrue(post.IsFailure ? post.Error.ToString() : null);
    }

    private async Task<WarehouseDocument> CreateSubmittedIssueAsync(RegressionSeedData seed, decimal quantity) =>
        await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Issue,
            seed.KeeperUserId,
            [(seed.NormalMaterialId, DocumentLineType.Normal, quantity)],
            (document, context) =>
            {
                IssueTo issueTo = IssueTo.Create(
                    document.Id, PartyType.OrganizationalUnit, seed.OrgUnitId, "Ledger guard test").Value;
                context.IssueTos.Add(issueTo);
            });

    private async Task<Result<PostingOutcome>> PostAsync(WarehouseDocument document, Guid postedBy)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator coordinator = scope.ServiceProvider
            .GetRequiredService<IDocumentPostingCoordinator>();
        return await coordinator.PostAsync(document.Id, document.RowVersion, postedBy, CancellationToken.None);
    }
}
