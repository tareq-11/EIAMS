using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.AuditLogs;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryBalances;
using Domain.Permissions;
using Domain.Roles;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Infrastructure.Database;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;
using Web.Api;

namespace IntegrationTests.InventoryBalances.Repair;

[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryBalanceRepairApiIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryBalanceRepairApiIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task MismatchPreviewExportAndRepair_EnforceGrantsScopeActorAuditAndStaleLedger()
    {
        HttpClient.DefaultRequestHeaders.Authorization = null;
        (await HttpClient.GetAsync("inventory/balances/mismatches"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await ReceiveAsync(seed, 10m);
        await CorruptBalanceAsync(seed.WarehouseId, seed.NormalMaterialId, 900m);
        Guid[] movementIdsBeforeRepair = await GetMovementIdsAsync();

        (Guid verifyOnlyUserId, AccessTokens verifyOnlyTokens) = await RegisterAndLoginAsync();
        await AssignScopedRoleAsync(
            verifyOnlyUserId,
            seed.WarehouseId,
            [WellKnownDottedPermissions.InventoryBalanceVerifyId]);
        Authenticate(verifyOnlyTokens.AccessToken);

        (await HttpClient.GetAsync("inventory/balances/mismatches"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync(
            $"inventory/balances/mismatches?warehouseId={seed.DestinationWarehouseId}"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await HttpClient.GetAsync("inventory/balances/mismatches/export?format=csv"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync("inventory/balances/repair", new
        {
            items = Array.Empty<object>(),
            reason = "unauthorized",
            confirmed = true
        })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (Guid repairUserId, AccessTokens repairTokens) = await RegisterAndLoginAsync();
        await AssignScopedRoleAsync(
            repairUserId,
            seed.WarehouseId,
            [
                WellKnownDottedPermissions.InventoryBalanceVerifyId,
                WellKnownDottedPermissions.InventoryBalanceRepairId
            ]);
        Authenticate(repairTokens.AccessToken);

        using HttpResponseMessage previewResponse =
            await HttpClient.GetAsync($"inventory/balances/mismatches?warehouseId={seed.WarehouseId}");
        previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument previewBody = await JsonDocument.ParseAsync(
            await previewResponse.Content.ReadAsStreamAsync());
        JsonElement page = previewBody.RootElement.GetProperty("data");
        JsonElement previewItem = page.GetProperty("items")[0];
        previewItem.GetProperty("kind").GetString().ShouldBe("Drifted");
        previewItem.GetProperty("cachedQuantity").GetDecimal().ShouldBe(900m);
        previewItem.GetProperty("ledgerQuantity").GetDecimal().ShouldBe(10m);
        previewItem.GetProperty("balanceRowVersion").GetInt32().ShouldBeGreaterThan(0);
        page.GetProperty("summary").GetProperty("mismatchCount").GetInt32().ShouldBe(1);

        using HttpResponseMessage exportResponse =
            await HttpClient.GetAsync($"inventory/balances/mismatches/export?warehouseId={seed.WarehouseId}&format=csv");
        exportResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        exportResponse.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
        string csv = await exportResponse.Content.ReadAsStringAsync();
        csv!.ShouldContain("المستودع");
        csv.ShouldContain("900");
        csv.ShouldContain("10");

        JsonElement repairItem = previewItem;
        int rowVersion = repairItem.GetProperty("balanceRowVersion").GetInt32();
        var repairPayload = new
        {
            items = new[]
            {
                new
                {
                    warehouseId = seed.WarehouseId,
                    materialId = seed.NormalMaterialId,
                    kind = "Drifted",
                    expectedCachedQuantity = 900m,
                    expectedRowVersion = rowVersion,
                    expectedLedgerQuantity = 10m
                }
            },
            reason = "HTTP repair from ledger",
            confirmed = true,
            actorId = seed.ManagerUserId // Unknown body field must never override authenticated IUserContext.
        };
        using HttpResponseMessage repairResponse =
            await HttpClient.PostAsJsonAsync("inventory/balances/repair", repairPayload);
        repairResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument repairedBody = await JsonDocument.ParseAsync(
            await repairResponse.Content.ReadAsStreamAsync());
        JsonElement repairedItem = repairedBody.RootElement.GetProperty("data").GetProperty("items")[0];
        repairedItem.GetProperty("beforeQuantity").GetDecimal().ShouldBe(900m);
        repairedItem.GetProperty("afterQuantity").GetDecimal().ShouldBe(10m);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            InventoryBalance balance = await context.InventoryBalances.AsNoTracking().SingleAsync(item =>
                item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.NormalMaterialId);
            balance.Quantity.ShouldBe(10m);
            Guid[] movementIdsAfter = await context.StockMovements.AsNoTracking()
                .Select(movement => movement.Id).OrderBy(id => id).ToArrayAsync();
            movementIdsAfter.ShouldBe(movementIdsBeforeRepair);

        AuditLog[] actorAudits = await context.AuditLogs.AsNoTracking()
            .Where(log => log.UserId == repairUserId && log.EntityId == balance.Id &&
                log.Summary != null)
            .ToArrayAsync();
        AuditLog audit = actorAudits.Single(log => log.Summary!.Contains("HTTP repair from ledger"));
            audit.Action.ShouldBe("Update");
            audit.Summary!.ShouldContain("900");
            audit.Summary!.ShouldContain("10");
        }

        // A fresh preview followed by a real post must make the old preview stale,
        // while leaving both the posted ledger fact and its matching cache intact.
        await CorruptBalanceAsync(seed.WarehouseId, seed.NormalMaterialId, 500m);
        using HttpResponseMessage stalePreviewResponse =
            await HttpClient.GetAsync($"inventory/balances/mismatches?warehouseId={seed.WarehouseId}");
        stalePreviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument stalePreview = await JsonDocument.ParseAsync(
            await stalePreviewResponse.Content.ReadAsStreamAsync());
        JsonElement staleItem = stalePreview.RootElement.GetProperty("data").GetProperty("items")[0];
        int staleVersion = staleItem.GetProperty("balanceRowVersion").GetInt32();
        long auditCountBeforeStale = await GetActorAuditCountAsync(repairUserId);
        await ReceiveAsync(seed, 2m);
        Guid[] ledgerIdsBeforeStaleAttempt = await GetMovementIdsAsync();

        using HttpResponseMessage staleResponse = await HttpClient.PostAsJsonAsync(
            "inventory/balances/repair",
            new
            {
                items = new[]
                {
                    new
                    {
                        warehouseId = seed.WarehouseId,
                        materialId = seed.NormalMaterialId,
                        kind = "Drifted",
                        expectedCachedQuantity = 500m,
                        expectedRowVersion = staleVersion,
                        expectedLedgerQuantity = 10m
                    }
                },
                reason = "stale attempt",
                confirmed = true
            });
        staleResponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using JsonDocument staleError = await JsonDocument.ParseAsync(
            await staleResponse.Content.ReadAsStreamAsync());
        staleError.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("INVENTORY_BALANCES_REPAIR_STALE_PREVIEW");

        await using AsyncServiceScope finalScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext finalContext = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        decimal finalLedger = await finalContext.StockMovements.AsNoTracking()
            .Where(movement => movement.WarehouseId == seed.WarehouseId &&
                movement.MaterialId == seed.NormalMaterialId)
            .SumAsync(movement => movement.QuantityDelta);
        decimal finalCache = await finalContext.InventoryBalances.AsNoTracking()
            .Where(balance => balance.WarehouseId == seed.WarehouseId &&
                balance.MaterialId == seed.NormalMaterialId)
            .Select(balance => balance.Quantity)
            .SingleAsync();
        finalLedger.ShouldBe(12m);
        finalCache.ShouldBe(finalLedger);
        (await finalContext.StockMovements.AsNoTracking().Select(movement => movement.Id)
            .OrderBy(id => id).ToArrayAsync()).ShouldBe(ledgerIdsBeforeStaleAttempt);
        (await GetActorAuditCountAsync(repairUserId)).ShouldBe(auditCountBeforeStale);
    }

    [Fact]
    public async Task PermissionMigration_SeedsNamesAndScopeButNeverGrantsTheNewPermissionsByDefault()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Permission[] permissions = await context.Permissions.AsNoTracking()
            .Where(permission => permission.Id == WellKnownDottedPermissions.InventoryBalanceVerifyId ||
                permission.Id == WellKnownDottedPermissions.InventoryBalanceRepairId)
            .ToArrayAsync();
        permissions.Length.ShouldBe(2);
        permissions.ShouldAllBe(permission =>
            !string.IsNullOrWhiteSpace(permission.NameAr) &&
            permission.NameAr.Any(character => character >= '\u0600' && character <= '\u06ff'));

        (await context.RolePermissions.AsNoTracking().CountAsync(grant =>
            WellKnownRoles.SeededIds.Contains(grant.RoleId) &&
            (grant.PermissionId == WellKnownDottedPermissions.InventoryBalanceVerifyId ||
             grant.PermissionId == WellKnownDottedPermissions.InventoryBalanceRepairId)))
            .ShouldBe(0);
    }

    private async Task AssignScopedRoleAsync(Guid userId, Guid warehouseId, Guid[] permissions)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.UserRoleScopes.Where(assignment => assignment.UserId == userId).ExecuteDeleteAsync();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Balance repair {roleId:N}", "دور إصلاح اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(permissions.Select(permissionId =>
            RolePermission.Create(roleId, permissionId)));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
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
        Application.Abstractions.Posting.IDocumentPostingCoordinator posting = scope.ServiceProvider
            .GetRequiredService<Application.Abstractions.Posting.IDocumentPostingCoordinator>();
        Result<Application.Abstractions.Posting.PostingOutcome> result = await posting.PostAsync(
            receiving.Id, receiving.RowVersion, seed.ManagerUserId, CancellationToken.None);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
    }

    private async Task CorruptBalanceAsync(Guid warehouseId, Guid materialId, decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.inventory_balances SET quantity = {quantity}
            WHERE warehouse_id = {warehouseId} AND material_id = {materialId}
            """)).ShouldBe(1);
    }

    private async Task<Guid[]> GetMovementIdsAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.StockMovements.AsNoTracking()
            .Select(movement => movement.Id)
            .OrderBy(id => id)
            .ToArrayAsync();
    }

    private async Task<long> GetActorAuditCountAsync(Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.AuditLogs.AsNoTracking().LongCountAsync(log => log.UserId == userId);
    }
}
