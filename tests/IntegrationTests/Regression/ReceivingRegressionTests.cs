using Application.Abstractions.Posting;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.ReceivingInfos;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Domain.DocumentAttachments;
using Domain.Materials;
using Domain.TransferInfos;
using Domain.UserRoleScopes;
using Domain.Roles;
using Domain.Custodies;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;
using System.Text.Json;

namespace IntegrationTests.Regression;

[Collection(nameof(IntegrationTestCollection))]
public sealed class ReceivingRegressionTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public ReceivingRegressionTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task ReceivingFlow_HappyPath_Should_CreateMovementsUpdateBalanceAndGenerateAssets()
    {
        // 1. Arrange & Seed
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);

        // 2. Create and Submit Receiving Document
        WarehouseDocument doc = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [
                (seed.NormalMaterialId, DocumentLineType.Normal, 10m),
                (seed.AssetMaterialId, DocumentLineType.Asset, 2m)
            ],
            (document, context) =>
            {
                ReceivingInfo info = ReceivingInfo.Create(document.Id, "Supplier ACME", "INV-999", ReceivingType.Supplier).Value;
                context.ReceivingInfos.Add(info);
            });

        // 3. Post Document
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator postingCoordinator = scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> postResult = await postingCoordinator.PostAsync(doc.Id, doc.RowVersion, seed.ManagerUserId, CancellationToken.None);

        // 4. Assert
        postResult.IsSuccess.ShouldBeTrue($"Posting failed: {postResult.Error.Code} - {postResult.Error.Description}");

        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument postedDoc = await context.WarehouseDocuments.SingleAsync(d => d.Id == doc.Id);
        postedDoc.DocumentStatus.ShouldBe(DocumentStatus.Posted);

        // Verify Movements
        List<StockMovement> movements = await context.StockMovements.Where(m => m.DocumentId == doc.Id).ToListAsync();
        movements.Count.ShouldBe(2);
        movements.ShouldAllBe(m => m.MovementType == MovementType.Receipt);
        movements.Single(m => m.MaterialId == seed.NormalMaterialId).QuantityDelta.ShouldBe(10m);
        movements.Single(m => m.MaterialId == seed.AssetMaterialId).QuantityDelta.ShouldBe(2m);

        // Verify Balances
        decimal normalBalance = await context.InventoryBalances
            .Where(b => b.WarehouseId == seed.WarehouseId && b.MaterialId == seed.NormalMaterialId)
            .Select(b => b.Quantity)
            .SingleAsync();
        normalBalance.ShouldBe(10m);

        decimal assetBalance = await context.InventoryBalances
            .Where(b => b.WarehouseId == seed.WarehouseId && b.MaterialId == seed.AssetMaterialId)
            .Select(b => b.Quantity)
            .SingleAsync();
        assetBalance.ShouldBe(2m);

        // Verify Assets created for asset material line
        List<Asset> assets = await context.Assets.Where(a => a.MaterialId == seed.AssetMaterialId && a.WarehouseId == seed.WarehouseId).ToListAsync();
        assets.Count.ShouldBe(2);
        assets.Select(a => a.AssetNumber).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task HistoricalReceiptRead_ShouldRedactCurrentWarehouseAfterTransfer_AndPreserveAssetFacts()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        WarehouseDocument receipt = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [
                (seed.AssetMaterialId, DocumentLineType.Asset, 1m),
                (seed.NormalMaterialId, DocumentLineType.Normal, 1m)
            ]);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            IDocumentPostingCoordinator coordinator = scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
            Result<PostingOutcome> postedReceipt = await coordinator.PostAsync(
                receipt.Id, receipt.RowVersion, seed.ManagerUserId, CancellationToken.None);
            postedReceipt.IsSuccess.ShouldBeTrue();
        }

        Guid assetId;
        Guid destinationReturnDocumentId;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Asset asset = await context.Assets.SingleAsync(item => item.ReceiptLineId != null &&
                context.DocumentLines.Any(line => line.Id == item.ReceiptLineId && line.DocumentId == receipt.Id));
            assetId = asset.Id;

            Material material = await context.Materials.SingleAsync(item => item.Id == seed.NormalMaterialId);
            DocumentLineProvenance provenance = DocumentLineProvenance.Create(
                material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
            var transfer = WarehouseDocument.CreateDraft(
                Guid.NewGuid(), seed.WarehouseId, DocumentType.Transfer, $"TR-{Guid.NewGuid():N}"[..12]);
            DocumentLine transferLine = DocumentLine.Create(
                Guid.NewGuid(), transfer.Id, seed.NormalMaterialId, DocumentLineType.Normal,
                1m, null, 1m, null, null, null, provenance: provenance).Value;
            context.WarehouseDocuments.Add(transfer);
            context.DocumentLines.Add(transferLine);
            context.TransferInfos.Add(TransferInfo.Create(transfer.Id, seed.DestinationWarehouseId, "asset relocation").Value);
            await context.SaveChangesAsync();

            var returnDocument = WarehouseDocument.CreateDraft(
                Guid.NewGuid(), seed.DestinationWarehouseId, DocumentType.Return, $"RET-{Guid.NewGuid():N}"[..12]);
            context.WarehouseDocuments.Add(returnDocument);
            await context.SaveChangesAsync();
            destinationReturnDocumentId = returnDocument.Id;
            Custody custody = Custody.Open(
                Guid.NewGuid(), asset.Id, PartyType.Employee, seed.EmployeeId, CustodyKind.Personal,
                receipt.Id, DateTime.UtcNow.AddMinutes(-2)).Value;
            custody.Close(destinationReturnDocumentId, DateTime.UtcNow.AddMinutes(-1)).IsSuccess.ShouldBeTrue();
            context.Custodies.Add(custody);
            await context.SaveChangesAsync();
            var attachment = DocumentAttachment.Create(
                Guid.NewGuid(), transfer.Id, AttachmentType.SignedOriginal, $"/storage/{Guid.NewGuid():N}.pdf",
                "transfer.pdf", "application/pdf", 100, "transfer-hash", seed.ManagerUserId, DateTime.UtcNow);
            context.DocumentAttachments.Add(attachment);
            await context.SaveChangesAsync();
            transfer.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
            transfer.UpdatePaperReference("TR-PAPER", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
            transfer.Submit().IsSuccess.ShouldBeTrue();
            await context.SaveChangesAsync();

            IDocumentPostingCoordinator coordinator = scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
            Result<PostingOutcome> postedTransfer = await coordinator.PostAsync(
                transfer.Id, transfer.RowVersion, seed.ManagerUserId, CancellationToken.None);
            postedTransfer.IsSuccess.ShouldBeTrue($"Transfer failed: {postedTransfer.Error.Code}");

            // Individual-asset Transfer lines are explicitly deferred in v1 by
            // TransferSubmissionValidator. Model the post-transfer asset state here while keeping
            // a real, posted Transfer document as the historical reference under test.
            asset.MoveToWarehouse(seed.DestinationWarehouseId).IsSuccess.ShouldBeTrue();
            context.AssetMovementHistories.Add(Domain.AssetMovementHistories.AssetMovementHistory.Create(
                Guid.NewGuid(), asset.Id, transfer.Id, Domain.Common.AssetMovementType.Transferred,
                DateTime.UtcNow).Value);
            await context.SaveChangesAsync();
        }

        AccessTokens sourceTokens = await CreateScopedUserAsync(
            WellKnownRoles.WarehouseKeeperId, ScopeType.Warehouse, seed.WarehouseId);
        Authenticate(sourceTokens.AccessToken);
        using JsonDocument sourceReceipt = await ReadJsonAsync(
            await HttpClient.GetAsync($"warehouse-documents/{receipt.Id}"));
        JsonElement receiptAsset = sourceReceipt.RootElement.GetProperty("data").GetProperty("lines")
            .EnumerateArray().SelectMany(line => line.GetProperty("assets").EnumerateArray())
            .Single(item => item.GetProperty("id").GetGuid() == assetId);
        receiptAsset.GetProperty("warehouseId").ValueKind.ShouldBe(JsonValueKind.Null);
        receiptAsset.GetProperty("assetNumber").GetString().ShouldNotBeNullOrWhiteSpace();
        receiptAsset.GetProperty("acquisitionDate").GetString().ShouldNotBeNullOrWhiteSpace();

        Guid assetOnlyRoleId = await CreateAssetAndAuditOnlyWarehouseRoleAsync();
        AccessTokens destinationTokens = await CreateScopedUserAsync(
            assetOnlyRoleId, ScopeType.Warehouse, seed.DestinationWarehouseId);
        Authenticate(destinationTokens.AccessToken);
        using JsonDocument hiddenHistory = await ReadJsonAsync(
            await HttpClient.GetAsync($"assets/{assetId}/movements?page=1&pageSize=1"));
        JsonElement hiddenPage = hiddenHistory.RootElement.GetProperty("data");
        hiddenHistory.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32()
            .ShouldBe(2);
        hiddenPage.GetArrayLength().ShouldBe(1);
        foreach (JsonElement item in hiddenPage.EnumerateArray())
        {
            item.GetProperty("documentId").ValueKind.ShouldBe(JsonValueKind.Null);
            item.GetProperty("documentReferenceNumber").ValueKind.ShouldBe(JsonValueKind.Null);
            item.GetProperty("documentType").ValueKind.ShouldBe(JsonValueKind.Null);
            item.GetProperty("movementType").GetString().ShouldNotBeNullOrWhiteSpace();
            item.GetProperty("movedAtUtc").GetDateTime().ShouldNotBe(default);
        }

        using JsonDocument hiddenCustody = await ReadJsonAsync(
            await HttpClient.GetAsync($"assets/{assetId}/custody-timeline?page=1&pageSize=1"));
        JsonElement custodyEvent = hiddenCustody.RootElement.GetProperty("data").EnumerateArray().Single();
        custodyEvent.GetProperty("holderId").ValueKind.ShouldBe(JsonValueKind.Null);
        custodyEvent.GetProperty("issueDocumentId").ValueKind.ShouldBe(JsonValueKind.Null);
        custodyEvent.GetProperty("returnDocumentId").ValueKind.ShouldBe(JsonValueKind.Null);
        hiddenCustody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);

        AccessTokens siteTokens = await CreateScopedUserAsync(
            WellKnownRoles.WarehouseManagerId, ScopeType.Site, seed.SiteId);
        Authenticate(siteTokens.AccessToken);
        using JsonDocument siteReceipt = await ReadJsonAsync(
            await HttpClient.GetAsync($"warehouse-documents/{receipt.Id}"));
        JsonElement visibleReceiptAsset = siteReceipt.RootElement.GetProperty("data").GetProperty("lines")
            .EnumerateArray().SelectMany(line => line.GetProperty("assets").EnumerateArray())
            .Single(item => item.GetProperty("id").GetGuid() == assetId);
        visibleReceiptAsset.GetProperty("warehouseId").GetGuid().ShouldBe(seed.DestinationWarehouseId);
        using JsonDocument visibleHistory = await ReadJsonAsync(
            await HttpClient.GetAsync($"assets/{assetId}/movements?page=1&pageSize=1"));
        visibleHistory.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(2);
        visibleHistory.RootElement.GetProperty("data")[0].GetProperty("documentId").ValueKind
            .ShouldBe(JsonValueKind.String);
        using JsonDocument visibleCustody = await ReadJsonAsync(
            await HttpClient.GetAsync($"assets/{assetId}/custody-timeline?page=1&pageSize=1"));
        JsonElement visibleCustodyEvent = visibleCustody.RootElement.GetProperty("data")[0];
        visibleCustodyEvent.GetProperty("holderId").GetGuid().ShouldBe(seed.EmployeeId);
        visibleCustodyEvent.GetProperty("issueDocumentId").GetGuid().ShouldBe(receipt.Id);
        visibleCustodyEvent.GetProperty("returnDocumentId").GetGuid().ShouldBe(destinationReturnDocumentId);

        await using AsyncServiceScope missingWarehouseScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext missingWarehouseContext = missingWarehouseScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await missingWarehouseContext.Assets.Where(item => item.Id == assetId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.WarehouseId, (Guid?)null));
        using JsonDocument missingWarehouseReceipt = await ReadJsonAsync(
            await HttpClient.GetAsync($"warehouse-documents/{receipt.Id}"));
        JsonElement safeMissingWarehouseAsset = missingWarehouseReceipt.RootElement.GetProperty("data").GetProperty("lines")
            .EnumerateArray().SelectMany(line => line.GetProperty("assets").EnumerateArray())
            .Single(item => item.GetProperty("id").GetGuid() == assetId);
        safeMissingWarehouseAsset.GetProperty("warehouseId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private async Task<AccessTokens> CreateScopedUserAsync(Guid roleId, ScopeType scopeType, Guid scopeId)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, scopeType, scopeId));
        await context.SaveChangesAsync();
        return tokens;
    }

    private async Task<Guid> CreateAssetAndAuditOnlyWarehouseRoleAsync()
    {
        var roleId = Guid.NewGuid();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.Roles.Add(Role.Create(roleId, $"ASSET_AUDIT_READ_{roleId:N}", "قارئ الأصول والتدقيق", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, Domain.Permissions.WellKnownDottedPermissions.AssetViewId),
            RolePermission.Create(roleId, Domain.Permissions.WellKnownDottedPermissions.AuditViewId));
        await context.SaveChangesAsync();
        return roleId;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
}
