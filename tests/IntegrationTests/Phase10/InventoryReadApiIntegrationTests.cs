using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Application.Reports.Assets;
using Application.Reports.CountAdjustments;
using Application.Reports.Csv;
using Application.Reports.Documents;
using Application.Reports.Inventory;
using Application.StockMovements.GetList;
using Domain.Common;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.DocumentLines;
using Domain.DocumentAttachments;
using Domain.InventoryBalances;
using Domain.InventoryAdjustments;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.StockMovements;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Domain.WarehouseMaterialSettings;
using Infrastructure.Database;
using IntegrationTests.Performance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.Phase10;

[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryReadApiIntegrationTests : BaseIntegrationTest
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryReadApiIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task GlobalInventoryReads_Should_RestrictEveryResultToAssignedWarehouse()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act + Assert: global balance list contains only the assigned warehouse.
        HttpResponseMessage balancesResponse = await HttpClient.GetAsync(
            "inventory/balances?search=%D9%85%D8%A7%D8%AF%D8%A9&page=1&pageSize=10");
        string balancesJson = await balancesResponse.Content.ReadAsStringAsync();
        balancesResponse.StatusCode.ShouldBe(HttpStatusCode.OK, balancesJson);
        using var balancesBody = JsonDocument.Parse(balancesJson);
        JsonElement balances = balancesBody.RootElement.GetProperty("data");
        balances.GetArrayLength().ShouldBe(1);
        balances[0].GetProperty("warehouseId").GetGuid().ShouldBe(seed.AllowedWarehouseId);
        balancesBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);

        // A WarehouseId query parameter only narrows the authorized result; it cannot expand Scope.
        HttpResponseMessage outsideFilterResponse = await HttpClient.GetAsync(
            $"inventory/balances?warehouseId={seed.OutsideWarehouseId}&page=1&pageSize=10");
        outsideFilterResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var outsideFilterBody = JsonDocument.Parse(
            await outsideFilterResponse.Content.ReadAsStringAsync());
        outsideFilterBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
        outsideFilterBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);

        // The same Scope rule is applied to both movement list and movement detail.
        HttpResponseMessage movementsResponse = await HttpClient.GetAsync(
            "inventory/movements?movementType=Receipt&page=1&pageSize=10");
        movementsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var movementsBody = JsonDocument.Parse(await movementsResponse.Content.ReadAsStringAsync());
        JsonElement movements = movementsBody.RootElement.GetProperty("data");
        movements.GetArrayLength().ShouldBe(1);
        movements[0].GetProperty("id").GetGuid().ShouldBe(seed.AllowedMovementId);
        movements[0].GetProperty("documentReferenceNumber").GetString().ShouldBe(seed.AllowedDocumentReference);

        HttpResponseMessage allowedDetailResponse = await HttpClient.GetAsync(
            $"inventory/movements/{seed.AllowedMovementId}");
        allowedDetailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage outsideDetailResponse = await HttpClient.GetAsync(
            $"inventory/movements/{seed.OutsideMovementId}");
        outsideDetailResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        HttpResponseMessage allowedAttachments = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.AllowedDocumentId}/attachments");
        allowedAttachments.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var attachmentBody = JsonDocument.Parse(await allowedAttachments.Content.ReadAsStringAsync()))
        {
            JsonElement allowedAttachment = attachmentBody.RootElement.GetProperty("data")[0];
            allowedAttachment.GetProperty("replacedByAttachmentId").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        HttpResponseMessage outsideAttachments = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.OutsideDocumentId}/attachments");
        outsideAttachments.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        HttpResponseMessage documentMovements = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.AllowedDocumentId}/stock-movements?page=1&pageSize=10");
        documentMovements.StatusCode.ShouldBe(HttpStatusCode.OK, await documentMovements.Content.ReadAsStringAsync());
        using (var movementBody = JsonDocument.Parse(await documentMovements.Content.ReadAsStringAsync()))
        {
            JsonElement movementsForDocument = movementBody.RootElement.GetProperty("data");
            movementsForDocument.GetArrayLength().ShouldBe(1);
            movementsForDocument[0].GetProperty("warehouseId").GetGuid().ShouldBe(seed.AllowedWarehouseId);
            movementBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);
        }

        HttpResponseMessage swappedAttachment = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.AllowedDocumentId}/attachments/{seed.OutsideAttachmentId}/content");
        swappedAttachment.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var upload = new MultipartFormDataContent();
        using var file = new ByteArrayContent("%PDF-1.7\nscoped-test"u8.ToArray());
        using var attachmentType = new StringContent("SignedOriginal");
        using var expectedRowVersion = new StringContent("1");
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        upload.Add(file, "File", "outside.pdf");
        upload.Add(attachmentType, "AttachmentType");
        upload.Add(expectedRowVersion, "ExpectedRowVersion");
        HttpResponseMessage outsideUpload = await HttpClient.PostAsync(
            $"warehouse-documents/{seed.OutsideDocumentId}/attachments",
            upload);
        outsideUpload.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        HttpResponseMessage outsideDelete = await HttpClient.DeleteAsync(
            $"warehouse-documents/{seed.OutsideDocumentId}/attachments/{seed.OutsideAttachmentId}" +
            "?expectedRowVersion=1");
        outsideDelete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task LowStockBalances_ShouldIncludeEqualThresholdExcludeInactiveAndMaterialsWithoutBalanceAndPaginateWithinScope()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        var zeroBalanceMaterialId = Guid.NewGuid();
        var inactiveMaterialId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8];

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Material material = await context.Materials.SingleAsync(item => item.Id == seed.MaterialId);
            MaterialFamily family = await context.MaterialFamilies.SingleAsync(item => item.Id == material.FamilyId);
            UnitOfMeasure unit = await context.UnitsOfMeasure.SingleAsync(item => item.Id == material.BaseUnitId);
            var zeroBalanceMaterial = Material.Create(
                zeroBalanceMaterialId, family.Id, unit.Id, $"صفر {suffix}", null, $"ZB{suffix}",
                MaterialKind.Consumable, TrackingType.Quantity, false, null);
            var inactiveMaterial = Material.Create(
                inactiveMaterialId, family.Id, unit.Id, $"غير فعال {suffix}", null, $"IN{suffix}",
                MaterialKind.Consumable, TrackingType.Quantity, false, null);
            WarehouseMaterialSetting zeroSetting = WarehouseMaterialSetting.Create(
                Guid.NewGuid(), seed.AllowedWarehouseId, seed.AssetMaterialId, 1m, 4m).Value;
            WarehouseMaterialSetting secondZeroSetting = WarehouseMaterialSetting.Create(
                Guid.NewGuid(), seed.AllowedWarehouseId, zeroBalanceMaterial.Id, 2m, 5m).Value;
            WarehouseMaterialSetting equalSetting = WarehouseMaterialSetting.Create(
                Guid.NewGuid(), seed.AllowedWarehouseId, seed.MaterialId, 5m, 9m).Value;
            WarehouseMaterialSetting inactiveSetting = WarehouseMaterialSetting.Create(
                Guid.NewGuid(), seed.AllowedWarehouseId, inactiveMaterial.Id, 1m, 3m).Value;
            inactiveSetting.SetStatus(Status.Inactive);
            WarehouseMaterialSetting outsideSetting = WarehouseMaterialSetting.Create(
                Guid.NewGuid(), seed.OutsideWarehouseId, zeroBalanceMaterial.Id, 1m, 3m).Value;

            context.AddRange(zeroBalanceMaterial, inactiveMaterial, zeroSetting, secondZeroSetting,
                equalSetting, inactiveSetting, outsideSetting);
            await context.SaveChangesAsync();
        }

        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        // BE-03: only settings backed by a ledger balance row are stock. A configured material with
        // no balance row (and an asset material that was never received) is not reported as a zero
        // balance; the inactive setting stays excluded and equality with the minimum is Low.
        HttpResponseMessage all = await HttpClient.GetAsync("inventory/balances/low-stock?page=1&pageSize=10");
        string allJson = await all.Content.ReadAsStringAsync();
        all.StatusCode.ShouldBe(HttpStatusCode.OK, allJson);
        using (var allBody = JsonDocument.Parse(allJson))
        {
            JsonElement data = allBody.RootElement.GetProperty("data");
            data.GetArrayLength().ShouldBe(1);
            allBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);
            JsonElement row = data[0];
            row.GetProperty("warehouseId").GetGuid().ShouldBe(seed.AllowedWarehouseId);
            row.GetProperty("materialId").GetGuid().ShouldBe(seed.MaterialId);
            row.GetProperty("quantity").GetDecimal().ShouldBe(5m);
            row.GetProperty("minQuantity").GetDecimal().ShouldBe(5m);
            row.GetProperty("quantity").GetDecimal()
                .ShouldBeLessThanOrEqualTo(row.GetProperty("minQuantity").GetDecimal());
            row.GetProperty("lastUpdatedUtc").ValueKind.ShouldBe(JsonValueKind.String);
        }

        // Pagination stays inside the same scoped result: one row, so page 1 holds it and page 2 is
        // an empty page rather than a window into another warehouse.
        HttpResponseMessage firstPage = await HttpClient.GetAsync("inventory/balances/low-stock?page=1&pageSize=1");
        string firstPageJson = await firstPage.Content.ReadAsStringAsync();
        firstPage.StatusCode.ShouldBe(HttpStatusCode.OK, firstPageJson);
        using (var firstBody = JsonDocument.Parse(firstPageJson))
        {
            firstBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
            firstBody.RootElement.GetProperty("pagination").GetProperty("page").GetInt32().ShouldBe(1);
            firstBody.RootElement.GetProperty("pagination").GetProperty("page_size").GetInt32().ShouldBe(1);
            firstBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);
            firstBody.RootElement.GetProperty("pagination").GetProperty("total_pages").GetInt32().ShouldBe(1);
            firstBody.RootElement.GetProperty("data")[0].GetProperty("materialId").GetGuid()
                .ShouldBe(seed.MaterialId);
        }

        HttpResponseMessage secondPage = await HttpClient.GetAsync("inventory/balances/low-stock?page=2&pageSize=1");
        secondPage.StatusCode.ShouldBe(HttpStatusCode.OK, await secondPage.Content.ReadAsStringAsync());
        using var secondBody = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
        secondBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
        secondBody.RootElement.GetProperty("pagination").GetProperty("page").GetInt32().ShouldBe(2);
        secondBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(1);
        secondBody.RootElement.GetProperty("pagination").GetProperty("total_pages").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task UiReadSurfaces_Should_ReturnOnlyScopedAdjustmentsAssetsAndReports()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        // Adjustments
        HttpResponseMessage adjustments = await HttpClient.GetAsync("adjustments?page=1&pageSize=10");
        adjustments.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var body = JsonDocument.Parse(await adjustments.Content.ReadAsStringAsync()))
        {
            body.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
            body.RootElement.GetProperty("data")[0].GetProperty("id").GetGuid().ShouldBe(seed.AllowedAdjustmentId);
        }

        (await HttpClient.GetAsync($"adjustments/{seed.AllowedAdjustmentId}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync($"adjustments/{seed.OutsideAdjustmentId}"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        HttpResponseMessage eligible = await HttpClient.GetAsync(
            "adjustments/disposal-eligible-assets?page=1&pageSize=10");
        eligible.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var body = JsonDocument.Parse(await eligible.Content.ReadAsStringAsync()))
        {
            body.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
            body.RootElement.GetProperty("data")[0].GetProperty("id").GetGuid().ShouldBe(seed.AllowedAssetId);
        }

        HttpResponseMessage eligibleOutsideFilter = await HttpClient.GetAsync(
            $"adjustments/disposal-eligible-assets?warehouseId={seed.OutsideWarehouseId}&page=1&pageSize=10");
        string eligibleOutsideFilterContent = await eligibleOutsideFilter.Content.ReadAsStringAsync();
        eligibleOutsideFilter.StatusCode.ShouldBe(HttpStatusCode.OK, eligibleOutsideFilterContent);
        using (var body = JsonDocument.Parse(eligibleOutsideFilterContent))
        {
            body.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
            body.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);
        }

        // Assets
        HttpResponseMessage assets = await HttpClient.GetAsync("assets?page=1&pageSize=10");
        assets.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var body = JsonDocument.Parse(await assets.Content.ReadAsStringAsync()))
        {
            body.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
            body.RootElement.GetProperty("data")[0].GetProperty("currentStatus").GetString().ShouldBe("InStock");
        }

        (await HttpClient.GetAsync($"assets/{seed.AllowedAssetId}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync($"assets/{seed.OutsideAssetId}"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await HttpClient.GetAsync($"assets/{seed.AllowedAssetId}/movements?page=1&pageSize=10"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Reports use the same fixed Scope boundary.
        string[] reportRoutes =
        [
            "reports/dashboard",
            "reports/inventory?page=1&pageSize=10",
            "reports/assets?page=1&pageSize=10",
            "reports/documents?page=1&pageSize=10",
            "reports/count-adjustments?page=1&pageSize=10"
        ];
        foreach (string route in reportRoutes)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(route);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        string[] pagedReportRoutes =
        [
            "reports/inventory?page=1&pageSize=10",
            "reports/assets?page=1&pageSize=10",
            "reports/documents?page=1&pageSize=10",
            "reports/count-adjustments?page=1&pageSize=10"
        ];
        foreach (string route in pagedReportRoutes)
        {
            HttpResponseMessage outsideScope = await HttpClient.GetAsync(
                $"{route}&warehouseId={seed.OutsideWarehouseId}");
            string outsideScopeContent = await outsideScope.Content.ReadAsStringAsync();
            outsideScope.StatusCode.ShouldBe(HttpStatusCode.OK, outsideScopeContent);

            using var outsideScopeBody = JsonDocument.Parse(outsideScopeContent);
            outsideScopeBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
            outsideScopeBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32()
                .ShouldBe(0);
        }
    }

    [Fact]
    public async Task DisposalEligibleAssets_ShouldReturnEmptyForEmptyWarehouseScope_AndRequireGlobalPermission()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        var emptySiteId = Guid.NewGuid();
        var assetViewerRoleId = Guid.NewGuid();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            string suffix = Guid.NewGuid().ToString("N")[..10];
            var organization = Organization.Create(Guid.NewGuid(), $"No-warehouse org {suffix}", $"NW{suffix}");
            context.Organizations.Add(organization);
            context.Sites.Add(Site.Create(emptySiteId, organization.Id, $"No-warehouse site {suffix}", $"NS{suffix}", "Empty site"));
            context.Roles.Add(Role.Create(assetViewerRoleId, $"Empty-scope asset viewer {assetViewerRoleId:N}", "دور اختباري", null));
            context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(assetViewerRoleId, ScopeType.Site));
            context.RolePermissions.Add(RolePermission.Create(assetViewerRoleId, WellKnownDottedPermissions.AssetViewId));
            UserRoleScope assignment = await context.UserRoleScopes.SingleAsync(item => item.UserId == userId);
            assignment.ReplaceAssignment(assetViewerRoleId, ScopeType.Site, emptySiteId);
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);
        HttpResponseMessage emptyScope = await HttpClient.GetAsync("adjustments/disposal-eligible-assets?page=1&pageSize=10");
        string emptyScopeContent = await emptyScope.Content.ReadAsStringAsync();
        emptyScope.StatusCode.ShouldBe(HttpStatusCode.OK, emptyScopeContent);
        using (var body = JsonDocument.Parse(emptyScopeContent))
        {
            body.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
            body.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);
        }

        var noAssetPermissionRoleId = Guid.NewGuid();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Roles.Add(Role.Create(noAssetPermissionRoleId, $"No-asset-permission viewer {noAssetPermissionRoleId:N}", "دور اختباري", null));
            context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(noAssetPermissionRoleId, ScopeType.Site));
            context.RolePermissions.Add(RolePermission.Create(noAssetPermissionRoleId, WellKnownDottedPermissions.ReportViewId));
            UserRoleScope assignment = await context.UserRoleScopes.SingleAsync(item => item.UserId == userId);
            assignment.ReplaceAssignment(noAssetPermissionRoleId, ScopeType.Site, emptySiteId);
            await context.SaveChangesAsync();
        }

        HttpResponseMessage denied = await HttpClient.GetAsync("adjustments/disposal-eligible-assets?page=1&pageSize=10");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReadListsAndReports_ShouldRejectOversizedPagesAndUnboundedDateRanges()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act + Assert
        string[] oversizedPageRoutes =
        [
            "reports/inventory?page=1&pageSize=101",
            "warehouse-documents?page=1&pageSize=101"
        ];
        foreach (string route in oversizedPageRoutes)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(route);
            string content = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, content);

            using var body = JsonDocument.Parse(content);
            body.RootElement.GetProperty("success").GetBoolean().ShouldBeFalse();
        }

        HttpResponseMessage oneSidedRange = await HttpClient.GetAsync(
            "reports/documents?fromUtc=2026-01-01T00:00:00Z&page=1&pageSize=10");
        oneSidedRange.StatusCode.ShouldBe(HttpStatusCode.BadRequest,
            await oneSidedRange.Content.ReadAsStringAsync());

        HttpResponseMessage oversizedRange = await HttpClient.GetAsync(
            "reports/count-adjustments?fromUtc=2025-01-01T00:00:00Z&toUtc=2026-01-03T00:00:00Z&page=1&pageSize=10");
        oversizedRange.StatusCode.ShouldBe(HttpStatusCode.BadRequest,
            await oversizedRange.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CsvExports_ShouldReturnAllFiveScopedCsvFilesAndIgnorePaginationParameters()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        string[] routes =
        [
            $"reports/inventory/export?warehouseId={seed.AllowedWarehouseId}&page=999999&pageSize=not-a-number",
            $"reports/assets/export?warehouseId={seed.AllowedWarehouseId}&format=csv",
            $"reports/count-adjustments/export?warehouseId={seed.AllowedWarehouseId}",
            $"reports/documents/export?warehouseId={seed.AllowedWarehouseId}&documentType=Receiving",
            $"inventory/movements/export?warehouseId={seed.AllowedWarehouseId}&materialId={seed.MaterialId}&sortBy=QuantityDelta&sortDirection=Ascending"
        ];

        foreach (string route in routes)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(route);
            byte[] content = await response.Content.ReadAsByteArrayAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, Encoding.UTF8.GetString(content));
            response.Content.Headers.ContentType?.ToString().ShouldBe("text/csv; charset=utf-8");
            response.Content.Headers.ContentDisposition?.FileNameStar.ShouldNotBeNull();
            response.Headers.GetValues("X-Export-Row-Limit").Single().ShouldBe("10000");
            response.Headers.CacheControl?.NoStore.ShouldBeTrue();
            int totalRows = int.Parse(response.Headers.GetValues("X-Export-Total-Rows").Single(), System.Globalization.CultureInfo.InvariantCulture);
            int exportedRows = int.Parse(response.Headers.GetValues("X-Export-Row-Count").Single(), System.Globalization.CultureInfo.InvariantCulture);
            exportedRows.ShouldBe(totalRows);
            content.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
            content[^2..].ShouldBe(Encoding.UTF8.GetBytes("\r\n"));
        }

        HttpResponseMessage outsideFilter = await HttpClient.GetAsync(
            $"reports/documents/export?warehouseId={seed.OutsideWarehouseId}");
        outsideFilter.StatusCode.ShouldBe(HttpStatusCode.OK);
        outsideFilter.Headers.GetValues("X-Export-Total-Rows").Single().ShouldBe("0");
        Encoding.UTF8.GetString(await outsideFilter.Content.ReadAsByteArrayAsync())
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(1);

        await AssertCsvRowsMatchJsonAsync<InventoryReportRow>(
            $"reports/inventory/export?warehouseId={seed.AllowedWarehouseId}&search=M",
            $"reports/inventory?warehouseId={seed.AllowedWarehouseId}&search=M&page=1&pageSize=100",
            row => [row.MaterialId.ToString("D"), row.MaterialCode, row.MaterialNameAr,
                CsvDocumentBuilder.FormatInvariant(row.TotalQuantity), CsvDocumentBuilder.FormatInvariant(row.WarehouseCount),
                CsvDocumentBuilder.FormatUtc(row.LastUpdatedUtc)]);
        await AssertCsvRowsMatchJsonAsync<AssetsReportRow>(
            $"reports/assets/export?warehouseId={seed.AllowedWarehouseId}",
            $"reports/assets?warehouseId={seed.AllowedWarehouseId}&page=1&pageSize=100",
            row => [row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName, row.CurrentStatus,
                CsvDocumentBuilder.FormatInvariant(row.AssetCount)]);
        await AssertCsvRowsMatchJsonAsync<CountAdjustmentsReportRow>(
            $"reports/count-adjustments/export?warehouseId={seed.AllowedWarehouseId}",
            $"reports/count-adjustments?warehouseId={seed.AllowedWarehouseId}&page=1&pageSize=100",
            row => [row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName,
                CsvDocumentBuilder.FormatInvariant(row.CountCount), CsvDocumentBuilder.FormatInvariant(row.ClosedCountCount),
                CsvDocumentBuilder.FormatInvariant(row.VarianceLineCount), CsvDocumentBuilder.FormatInvariant(row.NetVariance),
                CsvDocumentBuilder.FormatInvariant(row.AdjustmentCount), CsvDocumentBuilder.FormatInvariant(row.PostedAdjustmentCount),
                CsvDocumentBuilder.FormatInvariant(row.AdjustmentDifference)]);
        await AssertCsvRowsMatchJsonAsync<DocumentsReportRow>(
            $"reports/documents/export?warehouseId={seed.AllowedWarehouseId}&documentType=Receiving",
            $"reports/documents?warehouseId={seed.AllowedWarehouseId}&documentType=Receiving&page=1&pageSize=100",
            row => [row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName, row.DocumentType,
                row.DocumentStatus, CsvDocumentBuilder.FormatInvariant(row.DocumentCount),
                CsvDocumentBuilder.FormatUtc(row.LatestCreatedAtUtc), CsvDocumentBuilder.FormatUtc(row.LatestPostedAtUtc)]);
        await AssertCsvRowsMatchJsonAsync<StockMovementResponse>(
            $"inventory/movements/export?warehouseId={seed.AllowedWarehouseId}&materialId={seed.MaterialId}&sortBy=QuantityDelta&sortDirection=Ascending",
            $"inventory/movements?warehouseId={seed.AllowedWarehouseId}&materialId={seed.MaterialId}&sortBy=QuantityDelta&sortDirection=Ascending&page=1&pageSize=100",
            row => [row.Id.ToString("D"), row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName,
                row.MaterialId.ToString("D"), row.MaterialCode, row.MaterialNameAr, row.DocumentId.ToString("D"),
                row.DocumentReferenceNumber, row.LineId.ToString("D"), row.MovementType,
                CsvDocumentBuilder.FormatInvariant(row.QuantityDelta), CsvDocumentBuilder.FormatUtc(row.PostedAtUtc),
                row.PostedBy.ToString("D")]);
    }

    [Fact]
    public async Task CsvExports_ShouldRequireExistingGlobalPermissionsAndRejectUnsupportedFormat()
    {
        HttpResponseMessage anonymousResponse = await HttpClient.GetAsync("reports/inventory/export");
        anonymousResponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryViewWithoutReportPermissionAsync(userId, Guid.NewGuid());
        Authenticate(tokens.AccessToken);

        (await HttpClient.GetAsync("reports/inventory/export")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await HttpClient.GetAsync("inventory/movements/export")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (Guid reportUserId, AccessTokens reportTokens) = await RegisterAndLoginAsync();
        await GrantInventoryOnlyPermissionAsync(reportUserId, Guid.NewGuid());
        Authenticate(reportTokens.AccessToken);
        (await HttpClient.GetAsync("reports/inventory/export?format=json")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        string[] emptyScopeExportRoutes =
        [
            "reports/inventory/export",
            "reports/assets/export",
            "reports/count-adjustments/export",
            "reports/documents/export",
            "inventory/movements/export"
        ];
        foreach (string route in emptyScopeExportRoutes)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(route);
            string body = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
            response.Headers.GetValues("X-Export-Total-Rows").Single().ShouldBe("0");
            response.Headers.GetValues("X-Export-Row-Count").Single().ShouldBe("0");
        }

        (Guid noPermissionUserId, AccessTokens noPermissionTokens) = await RegisterAndLoginAsync();
        await GrantRoleWithoutInventoryPermissionAsync(noPermissionUserId);
        Authenticate(noPermissionTokens.AccessToken);
        (await HttpClient.GetAsync("inventory/movements/export")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task InventoryCsvExport_ShouldRejectTheCompleteResultWhenItExceedsTheRowLimit()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Material template = await context.Materials.AsNoTracking().FirstAsync();
            DateTime now = DateTime.UtcNow;
            var materials = new List<Material>(10_000);
            var balances = new List<InventoryBalance>(10_000);
            for (int index = 0; index < 9_999; index++)
            {
                var materialId = Guid.NewGuid();
                materials.Add(Material.Create(
                    materialId,
                    template.FamilyId,
                    template.BaseUnitId,
                    $"Export limit material {index:D5}",
                    null,
                    $"EXP-{Guid.NewGuid():N}"[..20],
                    MaterialKind.Consumable,
                    TrackingType.Quantity,
                    false,
                    null));
                balances.Add(InventoryBalance.CreateZero(Guid.NewGuid(), seed.AllowedWarehouseId, materialId, now));
            }

            context.AddRange(materials);
            context.AddRange(balances);
            await context.SaveChangesAsync();
        }

        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage atLimit = await HttpClient.GetAsync(
            $"reports/inventory/export?warehouseId={seed.AllowedWarehouseId}");
        string atLimitBody = await atLimit.Content.ReadAsStringAsync();
        atLimit.StatusCode.ShouldBe(HttpStatusCode.OK, atLimitBody);
        atLimit.Headers.GetValues("X-Export-Total-Rows").Single().ShouldBe("10000");
        atLimit.Headers.GetValues("X-Export-Row-Count").Single().ShouldBe("10000");

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Material template = await context.Materials.AsNoTracking().FirstAsync();
            var materialId = Guid.NewGuid();
            context.Add(Material.Create(
                materialId, template.FamilyId, template.BaseUnitId, "Export limit overflow", null,
                $"EXP-{Guid.NewGuid():N}"[..20], MaterialKind.Consumable, TrackingType.Quantity, false, null));
            context.Add(InventoryBalance.CreateZero(Guid.NewGuid(), seed.AllowedWarehouseId, materialId, DateTime.UtcNow));
            await context.SaveChangesAsync();
        }

        HttpResponseMessage response = await HttpClient.GetAsync(
            $"reports/inventory/export?warehouseId={seed.AllowedWarehouseId}");
        string content = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, content);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");
        using var body = JsonDocument.Parse(content);
        body.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("REPORTS_EXPORT_ROW_LIMIT_EXCEEDED");
        body.RootElement.GetProperty("error").GetProperty("details").GetProperty("limit").GetInt32().ShouldBe(10_000);
        body.RootElement.GetProperty("error").GetProperty("details").GetProperty("totalRows").GetInt32().ShouldBe(10_001);
    }

    [Fact]
    public async Task WarehouseDocumentDateFilter_ShouldUseAnExclusiveUpperBound_AndPreserveScope()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        DateTime fromUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime toUtc = fromUtc.AddDays(1);
        var atUpperBoundDocumentId = Guid.NewGuid();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            WarehouseDocument lowerBoundDocument = await context.WarehouseDocuments
                .SingleAsync(document => document.Id == seed.AllowedDocumentId);
            lowerBoundDocument.CreatedAtUtc = fromUtc;

            var upperBoundDocument = WarehouseDocument.CreateDraft(
                atUpperBoundDocumentId,
                seed.AllowedWarehouseId,
                DocumentType.Receiving,
                $"EXCLUSIVE-{atUpperBoundDocumentId:N}");
            context.WarehouseDocuments.Add(upperBoundDocument);
            await context.SaveChangesAsync();

            upperBoundDocument.CreatedAtUtc = toUtc;
            await context.SaveChangesAsync();
        }

        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        string period = "fromDateUtc=2026-01-01T00:00:00Z&toDateUtc=2026-01-02T00:00:00Z";

        // Act
        HttpResponseMessage allowedResponse = await HttpClient.GetAsync(
            $"warehouse-documents?warehouseId={seed.AllowedWarehouseId}&{period}&page=1&pageSize=10");
        HttpResponseMessage outsideScopeResponse = await HttpClient.GetAsync(
            $"warehouse-documents?warehouseId={seed.OutsideWarehouseId}&{period}&page=1&pageSize=10");

        // Assert
        string allowedContent = await allowedResponse.Content.ReadAsStringAsync();
        allowedResponse.StatusCode.ShouldBe(HttpStatusCode.OK, allowedContent);
        using (var body = JsonDocument.Parse(allowedContent))
        {
            Guid[] documentIds = body.RootElement.GetProperty("data")
                .EnumerateArray()
                .Select(document => document.GetProperty("id").GetGuid())
                .ToArray();
            documentIds.ShouldBe([seed.AllowedDocumentId]);
            documentIds.ShouldNotContain(atUpperBoundDocumentId);
        }

        string outsideScopeContent = await outsideScopeResponse.Content.ReadAsStringAsync();
        outsideScopeResponse.StatusCode.ShouldBe(HttpStatusCode.OK, outsideScopeContent);
        using var outsideScopeBody = JsonDocument.Parse(outsideScopeContent);
        outsideScopeBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
        outsideScopeBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Dashboard_Should_PreserveScopedTotals_AndUseABoundedQueryBudget()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        SqlCommandCounterInterceptor commandCounter =
            factory.Services.GetRequiredService<SqlCommandCounterInterceptor>();
        await HttpClient.GetAsync("reports/dashboard");
        commandCounter.Reset();

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("reports/dashboard");
        string content = await response.Content.ReadAsStringAsync();

        // Assert: the response remains restricted to the assigned warehouse; the second seeded
        // warehouse has nine units and must never be included in the five-unit total below.
        response.StatusCode.ShouldBe(HttpStatusCode.OK, content);
        using var body = JsonDocument.Parse(content);
        JsonElement data = body.RootElement.GetProperty("data");
        data.GetProperty("warehouseCount").GetInt32().ShouldBe(1);
        data.GetProperty("stockedMaterialCount").GetInt32().ShouldBe(1);
        data.GetProperty("totalOnHandQuantity").GetDecimal().ShouldBe(5m);
        data.GetProperty("assetCount").GetInt32().ShouldBe(1);
        data.GetProperty("activeCustodyCount").GetInt32().ShouldBe(0);
        data.GetProperty("openDocumentCount").GetInt32().ShouldBe(1);
        data.GetProperty("activeInventoryCountCount").GetInt32().ShouldBe(0);

        // One command reads the scoped dashboard metrics. The remaining allowance covers the
        // authorization-version/grant cache on a cold request; it prevents a regression to
        // independently querying each aggregate.
        // The dotted report gate adds bounded policy/scope reads before the aggregate query.
        commandCounter.CommandCount.ShouldBeLessThanOrEqualTo(8);
    }

    [Fact]
    public async Task Dashboard_Should_ReturnZeroPermittedMetrics_WhenRequestedWarehouseIsOutsideScope()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"reports/dashboard?warehouseId={seed.OutsideWarehouseId}");
        string content = await response.Content.ReadAsStringAsync();

        // Assert: filtering can narrow the assigned scope to no warehouses, but it must not
        // turn permitted optional metrics into null or expose the outside warehouse.
        response.StatusCode.ShouldBe(HttpStatusCode.OK, content);
        using var body = JsonDocument.Parse(content);
        JsonElement data = body.RootElement.GetProperty("data");
        data.GetProperty("warehouseCount").GetInt32().ShouldBe(0);
        data.GetProperty("stockedMaterialCount").GetInt32().ShouldBe(0);
        data.GetProperty("totalOnHandQuantity").GetDecimal().ShouldBe(0m);
        data.GetProperty("assetCount").GetInt32().ShouldBe(0);
        data.GetProperty("activeCustodyCount").GetInt32().ShouldBe(0);
        data.GetProperty("openDocumentCount").GetInt32().ShouldBe(0);
        data.GetProperty("activeInventoryCountCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Dashboard_Should_ReturnNullOnlyForMetricsWithoutPermission_WhenScopeHasNoWarehouses()
    {
        // Arrange: the assignment is valid from an authorization perspective, but its
        // warehouse was intentionally not created. This reaches the empty aggregate fallback.
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryOnlyPermissionAsync(userId, Guid.NewGuid());
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("reports/dashboard");
        string content = await response.Content.ReadAsStringAsync();

        // Inventory metrics remain visible with inventory.view, while each optional report
        // section is explicitly null without its section-specific permission.
        response.StatusCode.ShouldBe(HttpStatusCode.OK, content);
        using var body = JsonDocument.Parse(content);
        JsonElement data = body.RootElement.GetProperty("data");
        data.GetProperty("warehouseCount").GetInt32().ShouldBe(0);
        data.GetProperty("stockedMaterialCount").GetInt32().ShouldBe(0);
        data.GetProperty("totalOnHandQuantity").GetDecimal().ShouldBe(0m);
        data.GetProperty("assetCount").ValueKind.ShouldBe(JsonValueKind.Null);
        data.GetProperty("activeCustodyCount").ValueKind.ShouldBe(JsonValueKind.Null);
        data.GetProperty("openDocumentCount").ValueKind.ShouldBe(JsonValueKind.Null);
        data.GetProperty("activeInventoryCountCount").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task GlobalInventoryReads_Should_ReturnForbidden_WhenUserHasNoInventoryScopePermission()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantRoleWithoutInventoryPermissionAsync(userId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("inventory/balances?page=1&pageSize=10");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task InventorySortParameters_Should_AcceptOnlyTheExactContractMemberName()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        InventoryReadSeed seed = await SeedInventoryAsync(userId);
        await GrantWarehouseReadPermissionsAsync(userId, seed.AllowedWarehouseId);
        Authenticate(tokens.AccessToken);

        string[] balanceSortFields =
        [
            "WarehouseDisplayName", "MaterialDisplayName", "Quantity", "LastUpdated"
        ];
        string[] movementSortFields =
        [
            "PostedAt", "WarehouseDisplayName", "MaterialDisplayName", "MovementType", "QuantityDelta"
        ];

        // Act + Assert: every contracted member name is a value the wire accepts.
        foreach (string sortBy in balanceSortFields)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(
                $"inventory/balances?sortBy={sortBy}&sortDirection=Ascending&page=1&pageSize=10");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        foreach (string sortBy in movementSortFields)
        {
            HttpResponseMessage response = await HttpClient.GetAsync(
                $"inventory/movements?sortBy={sortBy}&sortDirection=Descending&page=1&pageSize=10");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        // A lower-case name, an ordinal and an unknown member are not contract values: the server
        // rejects them instead of silently ordering by a field the caller never named (D-INV-READ-01).
        foreach (string invalid in new[] { "postedat", "0", "unknown" })
        {
            HttpResponseMessage response = await HttpClient.GetAsync(
                $"inventory/balances?sortBy={invalid}&page=1&pageSize=10");
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());

            HttpResponseMessage direction = await HttpClient.GetAsync(
                $"inventory/balances?sortDirection={invalid}&page=1&pageSize=10");
            direction.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await direction.Content.ReadAsStringAsync());

            HttpResponseMessage movement = await HttpClient.GetAsync(
                $"inventory/movements?sortBy={invalid}&page=1&pageSize=10");
            movement.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await movement.Content.ReadAsStringAsync());
        }
    }

    private async Task AssertCsvRowsMatchJsonAsync<T>(
        string csvRoute,
        string jsonRoute,
        Func<T, IReadOnlyList<string?>> formatRow)
    {
        HttpResponseMessage csvResponse = await HttpClient.GetAsync(csvRoute);
        byte[] bytes = await csvResponse.Content.ReadAsByteArrayAsync();
        csvResponse.StatusCode.ShouldBe(HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        List<string[]> csvRows = ParseCsv(bytes);

        HttpResponseMessage jsonResponse = await HttpClient.GetAsync(jsonRoute);
        string json = await jsonResponse.Content.ReadAsStringAsync();
        jsonResponse.StatusCode.ShouldBe(HttpStatusCode.OK, json);
        using var jsonBody = JsonDocument.Parse(json);
        List<T> jsonRows = JsonSerializer.Deserialize<List<T>>(
            jsonBody.RootElement.GetProperty("data").GetRawText(), WebJsonOptions)!;

        csvRows.Count.ShouldBe(jsonRows.Count + 1);
        csvResponse.Headers.GetValues("X-Export-Total-Rows").Single()
            .ShouldBe(jsonRows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        for (int index = 0; index < jsonRows.Count; index++)
        {
            csvRows[index + 1].ShouldBe(formatRow(jsonRows[index]).ToArray());
        }
    }

    private static List<string[]> ParseCsv(byte[] content)
    {
        Encoding.UTF8.GetString(content, 0, 3).ShouldBe("\uFEFF");
        string csv = Encoding.UTF8.GetString(content, 3, content.Length - 3);
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;

        int index = 0;
        while (index < csv.Length)
        {
            char current = csv[index];
            if (quoted)
            {
                if (current == '"' && index + 1 < csv.Length && csv[index + 1] == '"')
                {
                    field.Append('"');
                    index += 2;
                    continue;
                }
                else if (current == '"')
                {
                    quoted = false;
                    index++;
                    continue;
                }
                else
                {
                    field.Append(current);
                    index++;
                    continue;
                }
            }

            if (current == '"')
            {
                quoted = true;
                index++;
            }
            else if (current == ',')
            {
                row.Add(field.ToString());
                field.Clear();
                index++;
            }
            else if (current == '\r' && index + 1 < csv.Length && csv[index + 1] == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row.ToArray());
                row.Clear();
                index += 2;
            }
            else
            {
                field.Append(current);
                index++;
            }
        }

        quoted.ShouldBeFalse();
        row.Count.ShouldBe(0);
        return rows;
    }

    private async Task<InventoryReadSeed> SeedInventoryAsync(Guid postedBy)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        DateTime now = DateTime.UtcNow;

        var organization = Organization.Create(Guid.NewGuid(), $"Organization {suffix}", $"O{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null);
        var allowedWarehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Allowed {suffix}", $"A{suffix}", "General", true);
        var outsideWarehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Outside {suffix}", $"X{suffix}", "General", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Piece {suffix}", $"P{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Domain {suffix}", $"D{suffix}");
        var category = MaterialCategory.Create(
            Guid.NewGuid(), domain.Id, null, $"Category {suffix}", $"C{suffix}");
        var family = MaterialFamily.Create(
            Guid.NewGuid(), category.Id, $"Family {suffix}", $"F{suffix}");
        var material = Material.Create(
            Guid.NewGuid(),
            family.Id,
            unit.Id,
            $"مادة {suffix}",
            $"Material {suffix}",
            $"M{suffix}",
            MaterialKind.Consumable,
            TrackingType.Quantity,
            false,
            null);
        var assetMaterial = Material.Create(
            Guid.NewGuid(),
            family.Id,
            unit.Id,
            $"أصل {suffix}",
            $"Asset {suffix}",
            $"AS{suffix}",
            MaterialKind.Asset,
            TrackingType.Serial,
            false,
            null);

        string allowedReference = $"ALLOW-{suffix}";
        var allowedDocument = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), allowedWarehouse.Id, DocumentType.Receiving, allowedReference);
        var outsideDocument = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), outsideWarehouse.Id, DocumentType.Receiving, $"OUT-{suffix}");
        var allowedAttachment = DocumentAttachment.Create(
            Guid.NewGuid(), allowedDocument.Id, AttachmentType.SignedOriginal, $"allowed-{suffix}",
            "signed.pdf", "application/pdf", 1, $"checksum-a-{suffix}", postedBy, now);
        var outsideAttachment = DocumentAttachment.Create(
            Guid.NewGuid(), outsideDocument.Id, AttachmentType.SignedOriginal, $"outside-{suffix}",
            "signed.pdf", "application/pdf", 1, $"checksum-x-{suffix}", postedBy, now,
            replacesAttachmentId: allowedAttachment.Id);
        Result<DocumentLine> allowedLine = DocumentLine.Create(
            Guid.NewGuid(), allowedDocument.Id, material.Id, DocumentLineType.Normal, 5m, unit.Id, 5m, null, null, null);
        Result<DocumentLine> outsideLine = DocumentLine.Create(
            Guid.NewGuid(), outsideDocument.Id, material.Id, DocumentLineType.Normal, 9m, unit.Id, 9m, null, null, null);
        Result<DocumentLine> allowedAssetLine = DocumentLine.Create(
            Guid.NewGuid(), allowedDocument.Id, assetMaterial.Id, DocumentLineType.Asset, 1m, unit.Id, 1m, null, null, null);
        Result<DocumentLine> outsideAssetLine = DocumentLine.Create(
            Guid.NewGuid(), outsideDocument.Id, assetMaterial.Id, DocumentLineType.Asset, 1m, unit.Id, 1m, null, null, null);
        allowedLine.IsSuccess.ShouldBeTrue();
        outsideLine.IsSuccess.ShouldBeTrue();
        allowedAssetLine.IsSuccess.ShouldBeTrue();
        outsideAssetLine.IsSuccess.ShouldBeTrue();

        var allowedBalance = InventoryBalance.CreateZero(
            Guid.NewGuid(), allowedWarehouse.Id, material.Id, now);
        var outsideBalance = InventoryBalance.CreateZero(
            Guid.NewGuid(), outsideWarehouse.Id, material.Id, now);
        allowedBalance.SetQuantity(5m, now).IsSuccess.ShouldBeTrue();
        outsideBalance.SetQuantity(9m, now).IsSuccess.ShouldBeTrue();

        Result<StockMovement> allowedMovement = StockMovement.Create(
            Guid.NewGuid(),
            allowedWarehouse.Id,
            material.Id,
            allowedDocument.Id,
            allowedLine.Value.Id,
            MovementType.Receipt,
            5m,
            postedBy,
            now);
        Result<StockMovement> outsideMovement = StockMovement.Create(
            Guid.NewGuid(),
            outsideWarehouse.Id,
            material.Id,
            outsideDocument.Id,
            outsideLine.Value.Id,
            MovementType.Receipt,
            9m,
            postedBy,
            now.AddMinutes(1));
        allowedMovement.IsSuccess.ShouldBeTrue();
        outsideMovement.IsSuccess.ShouldBeTrue();

        context.AddRange(
            organization,
            site,
            allowedWarehouse,
            outsideWarehouse,
            unit,
            domain,
            category,
            family,
            material,
            assetMaterial,
            allowedDocument,
            outsideDocument,
            allowedLine.Value,
            outsideLine.Value,
            allowedAssetLine.Value,
            outsideAssetLine.Value);
        await context.SaveChangesAsync();

        context.AddRange(allowedAttachment, outsideAttachment);
        await context.SaveChangesAsync();

        allowedDocument.UpdatePaperReference($"P-A-{suffix}", now.Year).IsSuccess.ShouldBeTrue();
        outsideDocument.UpdatePaperReference($"P-X-{suffix}", now.Year).IsSuccess.ShouldBeTrue();
        allowedDocument.SetSignedCopy(allowedAttachment.Id).IsSuccess.ShouldBeTrue();
        outsideDocument.SetSignedCopy(outsideAttachment.Id).IsSuccess.ShouldBeTrue();
        allowedDocument.Submit().IsSuccess.ShouldBeTrue();
        outsideDocument.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        allowedDocument.MarkPosted(postedBy, now).IsSuccess.ShouldBeTrue();
        outsideDocument.MarkPosted(postedBy, now).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        // An adversarial cross-warehouse child row models transfer documents: the parent is
        // visible, but the destination movement itself must still be filtered by its warehouse.
        Result<StockMovement> crossWarehouseChildMovement = StockMovement.Create(
            Guid.NewGuid(), outsideWarehouse.Id, material.Id, allowedDocument.Id, allowedLine.Value.Id,
            MovementType.TransferIn, 2m, postedBy, now.AddMinutes(2));
        crossWarehouseChildMovement.IsSuccess.ShouldBeTrue();

        Result<Asset> allowedAsset = Asset.CreateReceived(
            Guid.NewGuid(), assetMaterial.Id, allowedWarehouse.Id, allowedAssetLine.Value.Id,
            $"AA-{suffix}", DateOnly.FromDateTime(now), $"SA-{suffix}");
        Result<Asset> outsideAsset = Asset.CreateReceived(
            Guid.NewGuid(), assetMaterial.Id, outsideWarehouse.Id, outsideAssetLine.Value.Id,
            $"AX-{suffix}", DateOnly.FromDateTime(now), $"SX-{suffix}");
        allowedAsset.IsSuccess.ShouldBeTrue();
        outsideAsset.IsSuccess.ShouldBeTrue();
        Result<AssetMovementHistory> allowedAssetHistory = AssetMovementHistory.Create(
            Guid.NewGuid(), allowedAsset.Value.Id, allowedDocument.Id, AssetMovementType.Received, now);
        Result<AssetMovementHistory> outsideAssetHistory = AssetMovementHistory.Create(
            Guid.NewGuid(), outsideAsset.Value.Id, outsideDocument.Id, AssetMovementType.Received, now);
        allowedAssetHistory.IsSuccess.ShouldBeTrue();
        outsideAssetHistory.IsSuccess.ShouldBeTrue();

        var allowedAdjustmentDocument = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), allowedWarehouse.Id, DocumentType.Adjustment, $"ADJ-A-{suffix}");
        var outsideAdjustmentDocument = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), outsideWarehouse.Id, DocumentType.Adjustment, $"ADJ-X-{suffix}");
        Result<InventoryAdjustment> allowedAdjustment = InventoryAdjustment.Create(
            allowedAdjustmentDocument.Id, null, AdjustmentKind.DirectCorrection, $"Reason {suffix}");
        Result<InventoryAdjustment> outsideAdjustment = InventoryAdjustment.Create(
            outsideAdjustmentDocument.Id, null, AdjustmentKind.DirectCorrection, $"Outside {suffix}");
        allowedAdjustment.IsSuccess.ShouldBeTrue();
        outsideAdjustment.IsSuccess.ShouldBeTrue();
        Result<DocumentLine> allowedAdjustmentDocumentLine = DocumentLine.Create(
            Guid.NewGuid(), allowedAdjustmentDocument.Id, material.Id, DocumentLineType.Normal,
            2m, unit.Id, 2m, null, null, null);
        Result<DocumentLine> outsideAdjustmentDocumentLine = DocumentLine.Create(
            Guid.NewGuid(), outsideAdjustmentDocument.Id, material.Id, DocumentLineType.Normal,
            3m, unit.Id, 3m, null, null, null);
        allowedAdjustmentDocumentLine.IsSuccess.ShouldBeTrue();
        outsideAdjustmentDocumentLine.IsSuccess.ShouldBeTrue();
        Result<AdjustmentLine> allowedAdjustmentLine = AdjustmentLine.Create(
            allowedAdjustmentDocumentLine.Value.Id, allowedAdjustment.Value.Id, 2m, $"Reason {suffix}");
        Result<AdjustmentLine> outsideAdjustmentLine = AdjustmentLine.Create(
            outsideAdjustmentDocumentLine.Value.Id, outsideAdjustment.Value.Id, 3m, $"Outside {suffix}");
        allowedAdjustmentLine.IsSuccess.ShouldBeTrue();
        outsideAdjustmentLine.IsSuccess.ShouldBeTrue();

        context.AddRange(
            allowedAsset.Value,
            outsideAsset.Value,
            allowedAssetHistory.Value,
            outsideAssetHistory.Value,
            allowedAdjustmentDocument,
            outsideAdjustmentDocument,
            allowedAdjustment.Value,
            outsideAdjustment.Value,
            allowedAdjustmentDocumentLine.Value,
            outsideAdjustmentDocumentLine.Value,
            allowedAdjustmentLine.Value,
            outsideAdjustmentLine.Value);
        await context.SaveChangesAsync();

        context.AddRange(
            allowedBalance,
            outsideBalance,
            allowedMovement.Value,
            outsideMovement.Value,
            crossWarehouseChildMovement.Value);
        await context.SaveChangesAsync();

        return new InventoryReadSeed(
            allowedWarehouse.Id,
            outsideWarehouse.Id,
            material.Id,
            assetMaterial.Id,
            allowedMovement.Value.Id,
            outsideMovement.Value.Id,
            allowedReference,
            allowedDocument.Id,
            outsideDocument.Id,
            outsideAttachment.Id,
            allowedAsset.Value.Id,
            outsideAsset.Value.Id,
            allowedAdjustment.Value.Id,
            outsideAdjustment.Value.Id);
    }

    private async Task GrantWarehouseReadPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"InventoryViewer-{roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.InventoryViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.AssetViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.CustodyAssignId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.CountViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.ReportViewId));

        UserRoleScope? assignment = await context.UserRoleScopes.SingleOrDefaultAsync(item => item.UserId == userId);
        if (assignment is null)
        {
            context.UserRoleScopes.Add(UserRoleScope.Create(
                Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        }
        else
        {
            assignment.ReplaceAssignment(roleId, ScopeType.Warehouse, warehouseId);
        }

        await context.SaveChangesAsync();
    }

    private async Task GrantInventoryOnlyPermissionAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"InventoryOnly-{roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.InventoryViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.ReportViewId));

        UserRoleScope? assignment = await context.UserRoleScopes.SingleOrDefaultAsync(item => item.UserId == userId);
        if (assignment is null)
        {
            context.UserRoleScopes.Add(UserRoleScope.Create(
                Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        }
        else
        {
            assignment.ReplaceAssignment(roleId, ScopeType.Warehouse, warehouseId);
        }

        await context.SaveChangesAsync();
    }

    private async Task GrantInventoryViewWithoutReportPermissionAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"InventoryOnlyNoReport-{roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.InventoryViewId));
        UserRoleScope? assignment = await context.UserRoleScopes.SingleOrDefaultAsync(item => item.UserId == userId);
        if (assignment is null)
        {
            context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        }
        else
        {
            assignment.ReplaceAssignment(roleId, ScopeType.Warehouse, warehouseId);
        }

        await context.SaveChangesAsync();
    }

    private async Task GrantRoleWithoutInventoryPermissionAsync(Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"NoInventoryAccess-{roleId:N}", "دور اختباري", null));

        UserRoleScope? assignment = await context.UserRoleScopes.SingleOrDefaultAsync(item => item.UserId == userId);
        if (assignment is null)
        {
            context.UserRoleScopes.Add(UserRoleScope.Create(
                Guid.NewGuid(), userId, roleId, ScopeType.Enterprise, null));
        }
        else
        {
            assignment.ReplaceAssignment(roleId, ScopeType.Enterprise, null);
        }

        await context.SaveChangesAsync();
    }

    private sealed record InventoryReadSeed(
        Guid AllowedWarehouseId,
        Guid OutsideWarehouseId,
        Guid MaterialId,
        Guid AssetMaterialId,
        Guid AllowedMovementId,
        Guid OutsideMovementId,
        string AllowedDocumentReference,
        Guid AllowedDocumentId,
        Guid OutsideDocumentId,
        Guid OutsideAttachmentId,
        Guid AllowedAssetId,
        Guid OutsideAssetId,
        Guid AllowedAdjustmentId,
        Guid OutsideAdjustmentId);
}
