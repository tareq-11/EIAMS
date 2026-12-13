using System.Net;
using System.Text.Json;
using System.Net.Http.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Domain.Common;
using Domain.DocumentLines;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Authorization;

[Collection(nameof(IntegrationTestCollection))]
public sealed class DraftMaterialPickerIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public DraftMaterialPickerIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task DraftPicker_IntersectsDocumentWarehouseCapabilitiesBeforeSearchCountAndPaging()
    {
        PickerSeed seed = await SeedAsync();
        (Guid userId, string username) = await CreateScopedPickerUserAsync(seed.SourceWarehouseId);
        AccessTokens tokens = await LoginAsync(username);
        await using (AsyncServiceScope authorizationScope = factory.Services.CreateAsyncScope())
        {
            IScopeAuthorizationService auth = authorizationScope.ServiceProvider.GetRequiredService<IScopeAuthorizationService>();
            (await auth.HasPermissionInScopeAsync(userId, PermissionCodes.WarehouseDocuments.Edit,
                ScopeType.Warehouse, seed.SourceWarehouseId, CancellationToken.None)).ShouldBeTrue();
            (await auth.GetCatalogReadScopeAsync(userId, CancellationToken.None)).ShouldNotBeNull();
        }
        Authenticate(tokens.AccessToken);

        HttpResponseMessage pickerResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.TransferDraftId}/materials?search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        pickerResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await pickerResponse.Content.ReadAsStringAsync());
        using JsonDocument pickerBody = await JsonDocument.ParseAsync(await pickerResponse.Content.ReadAsStreamAsync());
        JsonElement pickerItems = pickerBody.RootElement.GetProperty("data");
        pickerItems.GetArrayLength().ShouldBe(1);
        pickerItems[0].GetProperty("id").GetGuid().ShouldBe(seed.SourceMaterialId);
        pickerBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(1);

        // Compatibility mode ignores operation relations; the seeded capability currently has Receiving only.
        using var capabilityFactory = new OperationCapabilitiesWebAppFactory(factory.DatabaseConnectionString);
        using HttpClient capabilityClient = capabilityFactory.CreateClient();
        capabilityClient.BaseAddress = new Uri("http://localhost/api/v1/");
        capabilityClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        HttpResponseMessage missingTransferResponse = await capabilityClient.GetAsync(
            $"warehouse-documents/{seed.TransferDraftId}/materials?search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        missingTransferResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await missingTransferResponse.Content.ReadAsStringAsync());
        using JsonDocument missingTransferBody = await JsonDocument.ParseAsync(await missingTransferResponse.Content.ReadAsStreamAsync());
        missingTransferBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(0);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.WarehouseCapabilityOperations.Add(WarehouseCapabilityOperation.Create(
                Guid.NewGuid(), seed.SourceCapabilityId, OperationType.Transfer));
            await context.SaveChangesAsync();
        }

        HttpResponseMessage allowedTransferResponse = await capabilityClient.GetAsync(
            $"warehouse-documents/{seed.TransferDraftId}/materials?search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        allowedTransferResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await allowedTransferResponse.Content.ReadAsStringAsync());
        using JsonDocument allowedTransferBody = await JsonDocument.ParseAsync(await allowedTransferResponse.Content.ReadAsStreamAsync());
        allowedTransferBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
        allowedTransferBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(1);

        // The existing catalog endpoint stays globally governed by catalog read scope, not by a draft.
        HttpResponseMessage catalogResponse = await HttpClient.GetAsync(
            $"catalog/materials?status=Active&search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        catalogResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await catalogResponse.Content.ReadAsStringAsync());
        using JsonDocument catalogBody = await JsonDocument.ParseAsync(await catalogResponse.Content.ReadAsStreamAsync());
            catalogBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(1);

        HttpResponseMessage inactiveResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.InactiveMaterialDraftId}/materials?search={Uri.EscapeDataString(seed.InactiveSearchTerm)}&page=1&pageSize=10");
        inactiveResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await inactiveResponse.Content.ReadAsStringAsync());
        using JsonDocument inactiveBody = await JsonDocument.ParseAsync(await inactiveResponse.Content.ReadAsStreamAsync());
        inactiveBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(0);

        (await HttpClient.GetAsync($"warehouse-documents/{Guid.NewGuid()}/materials?page=1&pageSize=10"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Adjustment mutation uses the existing manager-only edit+post rule, unlike ordinary drafts.
        (await HttpClient.GetAsync($"warehouse-documents/{seed.AdjustmentDraftId}/materials?page=1&pageSize=10"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (Guid _, string managerUsername) = await CreateScopedPickerUserAsync(seed.SourceWarehouseId, includePost: true);
        AccessTokens managerTokens = await LoginAsync(managerUsername);
        Authenticate(managerTokens.AccessToken);
        HttpResponseMessage adjustmentResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{seed.AdjustmentDraftId}/materials?search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        adjustmentResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await adjustmentResponse.Content.ReadAsStringAsync());
        using JsonDocument adjustmentBody = await JsonDocument.ParseAsync(await adjustmentResponse.Content.ReadAsStreamAsync());
        adjustmentBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task CreationPicker_AuthorizesContextBeforeSearchAndRechecksExactIds()
    {
        PickerSeed seed = await SeedAsync();
        int initialDocumentCount;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            initialDocumentCount = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .WarehouseDocuments.CountAsync();
        }
        (Guid _, string username) = await CreateCreationPickerUserAsync(seed.SourceWarehouseId, includeEditView: true);
        AccessTokens tokens = await LoginAsync(username);
        using var operationFactory = new OperationCapabilitiesWebAppFactory(factory.DatabaseConnectionString);
        using HttpClient client = operationFactory.CreateClient();
        client.BaseAddress = new Uri("http://localhost/api/v1/");
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        string baseQuery = $"warehouse-documents/creation-materials?warehouseId={seed.SourceWarehouseId}&documentType=Receiving&creationFlow=CompleteDraft";
        HttpResponseMessage searchResponse = await client.GetAsync($"{baseQuery}&search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        searchResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await searchResponse.Content.ReadAsStringAsync());
        using JsonDocument searchBody = await JsonDocument.ParseAsync(await searchResponse.Content.ReadAsStreamAsync());
        searchBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(1);
        searchBody.RootElement.GetProperty("data")[0].GetProperty("id").GetGuid().ShouldBe(seed.SourceMaterialId);

        HttpResponseMessage recheckResponse = await client.PostAsJsonAsync(
            $"warehouse-documents/creation-materials/recheck?warehouseId={seed.SourceWarehouseId}&documentType=Receiving&creationFlow=CompleteDraft",
            new { MaterialIds = new[] { seed.SourceMaterialId, seed.OtherMaterialId } });
        recheckResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await recheckResponse.Content.ReadAsStringAsync());
        using JsonDocument recheckBody = await JsonDocument.ParseAsync(await recheckResponse.Content.ReadAsStreamAsync());
        recheckBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(1);
        recheckBody.RootElement.GetProperty("data")[0].GetProperty("id").GetGuid().ShouldBe(seed.SourceMaterialId);

        HttpResponseMessage tooManyIds = await client.PostAsJsonAsync(
            $"warehouse-documents/creation-materials/recheck?warehouseId={seed.SourceWarehouseId}&documentType=Receiving&creationFlow=CompleteDraft",
            new { MaterialIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() });
        tooManyIds.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await tooManyIds.Content.ReadAsStringAsync());

        // The source capability allows Receiving only; search does not expose it for Transfer.
        HttpResponseMessage transferResponse = await client.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={seed.SourceWarehouseId}&documentType=Transfer&creationFlow=CompleteDraft&page=1&pageSize=10");
        transferResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument transferBody = await JsonDocument.ParseAsync(await transferResponse.Content.ReadAsStreamAsync());
        transferBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(0);

        (Guid _, string adjustmentUsername) = await CreateCreationPickerUserAsync(seed.SourceWarehouseId, includeEditView: false, includePost: true);
        AccessTokens adjustmentTokens = await LoginAsync(adjustmentUsername);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adjustmentTokens.AccessToken);
        HttpResponseMessage adjustmentCreateFlow = await client.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={seed.SourceWarehouseId}&documentType=Adjustment&creationFlow=Adjustment&page=1&pageSize=10");
        adjustmentCreateFlow.StatusCode.ShouldBe(HttpStatusCode.OK, await adjustmentCreateFlow.Content.ReadAsStringAsync());
        HttpResponseMessage adjustmentCompleteFlow = await client.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={seed.SourceWarehouseId}&documentType=Adjustment&creationFlow=CompleteDraft&page=1&pageSize=10");
        adjustmentCompleteFlow.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await adjustmentCompleteFlow.Content.ReadAsStringAsync());

        (Guid _, string managerUsername) = await CreateCreationPickerUserAsync(seed.SourceWarehouseId, includeEditView: true, includePost: true);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", (await LoginAsync(managerUsername)).AccessToken);
        HttpResponseMessage managerCompleteFlow = await client.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={seed.SourceWarehouseId}&documentType=Adjustment&creationFlow=CompleteDraft&page=1&pageSize=10");
        managerCompleteFlow.StatusCode.ShouldBe(HttpStatusCode.OK, await managerCompleteFlow.Content.ReadAsStringAsync());

        HttpResponseMessage inaccessibleWarehouse = await client.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={Guid.NewGuid()}&documentType=Receiving&creationFlow=CompleteDraft&page=1&pageSize=10");
        inaccessibleWarehouse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        HttpResponseMessage missingContext = await client.GetAsync(
            "warehouse-documents/creation-materials?documentType=Receiving&creationFlow=CompleteDraft&page=1&pageSize=10");
        missingContext.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (Guid _, string noCreateUsername) = await CreateCreationPickerUserAsync(
            seed.SourceWarehouseId, includeEditView: true, includePost: true, includeCreate: false);
        AccessTokens noCreateTokens = await LoginAsync(noCreateUsername);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", noCreateTokens.AccessToken);
        HttpResponseMessage noCreateSearch = await client.GetAsync(
            $"{baseQuery}&search={Uri.EscapeDataString(seed.SearchTerm)}&page=1&pageSize=10");
        noCreateSearch.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        HttpResponseMessage noCreateRecheck = await client.PostAsJsonAsync(
            $"warehouse-documents/creation-materials/recheck?warehouseId={seed.SourceWarehouseId}&documentType=Receiving&creationFlow=CompleteDraft",
            new { MaterialIds = new[] { seed.SourceMaterialId } });
        noCreateRecheck.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Authorization filters run before MVC model binding: missing Create wins over malformed query/body.
        HttpResponseMessage unauthorizedMalformedSearch = await client.GetAsync(
            "warehouse-documents/creation-materials?documentType=Receiving&creationFlow=CompleteDraft&page=1&pageSize=10");
        unauthorizedMalformedSearch.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        HttpResponseMessage unauthorizedMalformedRecheck = await client.PostAsJsonAsync(
            "warehouse-documents/creation-materials/recheck?documentType=Receiving&creationFlow=CompleteDraft",
            new { MaterialIds = Array.Empty<Guid>() });
        unauthorizedMalformedRecheck.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            int finalDocumentCount = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .WarehouseDocuments.CountAsync();
            finalDocumentCount.ShouldBe(initialDocumentCount);
        }
    }

    private async Task<PickerSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Picker org {suffix}", $"PKO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Picker site {suffix}", $"PKS{suffix}", null);
        var otherSite = Site.Create(Guid.NewGuid(), organization.Id, $"Picker other site {suffix}", $"PKT{suffix}", null);
        var sourceWarehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Picker source {suffix}", $"PKA{suffix}", "General", true);
        var otherWarehouse = Warehouse.Create(Guid.NewGuid(), otherSite.Id, $"Picker other {suffix}", $"PKB{suffix}", "General", true);
        context.AddRange(organization, site, otherSite, sourceWarehouse, otherWarehouse);

        var sourceDomain = MaterialDomain.Create(Guid.NewGuid(), $"Picker source domain {suffix}", $"PKD{suffix}A");
        var otherDomain = MaterialDomain.Create(Guid.NewGuid(), $"Picker other domain {suffix}", $"PKD{suffix}B");
        var sourceCategory = MaterialCategory.Create(Guid.NewGuid(), sourceDomain.Id, null, $"Picker category A {suffix}", $"PKC{suffix}A");
        var otherCategory = MaterialCategory.Create(Guid.NewGuid(), otherDomain.Id, null, $"Picker category B {suffix}", $"PKC{suffix}B");
        var sourceFamily = MaterialFamily.Create(Guid.NewGuid(), sourceCategory.Id, $"Picker family A {suffix}", $"PKF{suffix}A");
        var otherFamily = MaterialFamily.Create(Guid.NewGuid(), otherCategory.Id, $"Picker family B {suffix}", $"PKF{suffix}B");
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Picker unit {suffix}", $"PKU{suffix}", "Count");
        string searchTerm = $"PickerNeedle{suffix}";
        string inactiveSearchTerm = $"PickerInactiveOnly{suffix}";
        var sourceMaterial = Material.Create(Guid.NewGuid(), sourceFamily.Id, unit.Id,
            $"مادة {searchTerm} A", $"{searchTerm} Source", $"PMA{suffix}", MaterialKind.Consumable,
            TrackingType.Quantity, false, null);
        var otherMaterial = Material.Create(Guid.NewGuid(), otherFamily.Id, unit.Id,
            $"مادة {searchTerm} B", $"{searchTerm} Other", $"PMB{suffix}", MaterialKind.Consumable,
            TrackingType.Quantity, false, null);
        var inactiveMaterial = Material.Create(Guid.NewGuid(), sourceFamily.Id, unit.Id,
            $"مادة {inactiveSearchTerm}", $"{inactiveSearchTerm}", $"PMC{suffix}", MaterialKind.Consumable,
            TrackingType.Quantity, false, null);
        inactiveMaterial.SetStatus(MaterialStatus.Inactive);
        var sourceCapability = WarehouseCapability.Create(Guid.NewGuid(), sourceWarehouse.Id, sourceDomain.Id);
        var otherCapability = WarehouseCapability.Create(Guid.NewGuid(), otherWarehouse.Id, otherDomain.Id);
        context.AddRange(sourceDomain, otherDomain, sourceCategory, otherCategory, sourceFamily, otherFamily,
            unit, sourceMaterial, otherMaterial, inactiveMaterial, sourceCapability, otherCapability,
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), sourceCapability.Id, OperationType.Receiving));

        var transferDraft = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), sourceWarehouse.Id, DocumentType.Transfer, $"PICKER-{suffix}");
        var inactiveDraft = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), sourceWarehouse.Id, DocumentType.Receiving, $"PICKER-INACTIVE-{suffix}");
        var adjustmentDraft = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), sourceWarehouse.Id, DocumentType.Adjustment, $"PICKER-ADJUSTMENT-{suffix}");
        context.WarehouseDocuments.AddRange(transferDraft, inactiveDraft, adjustmentDraft);
        await context.SaveChangesAsync();

        return new PickerSeed(transferDraft.Id, inactiveDraft.Id, sourceMaterial.Id, searchTerm,
            inactiveSearchTerm, sourceWarehouse.Id, adjustmentDraft.Id, sourceCapability.Id, otherMaterial.Id);
    }

    private async Task<(Guid UserId, string Username)> CreateScopedPickerUserAsync(Guid warehouseId, bool includePost = false)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        string username = $"draft-picker-{Guid.NewGuid():N}";
        var user = User.Create(Guid.NewGuid(), $"{username}@example.test", username, "Draft", "Picker",
            passwordHasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Draft picker role {username}", "باحث مسودات", "Draft picker integration test");
        context.AddRange(user, role,
            RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse),
            RolePermission.Create(roleId, WellKnownDottedPermissions.CatalogViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, ScopeType.Warehouse, warehouseId));
        if (includePost)
        {
            context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId));
        }
        await context.SaveChangesAsync();
        return (user.Id, username);
    }

    private async Task<(Guid UserId, string Username)> CreateCreationPickerUserAsync(
        Guid warehouseId, bool includeEditView, bool includePost = false, bool includeCreate = true)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        string username = $"creation-picker-{Guid.NewGuid():N}";
        var user = User.Create(Guid.NewGuid(), $"{username}@example.test", username, "Creation", "Picker",
            passwordHasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Creation picker role {username}", "باحث إنشاء", "Creation picker integration test");
        context.AddRange(user, role,
            RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse),
            RolePermission.Create(roleId, WellKnownDottedPermissions.CatalogViewId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, ScopeType.Warehouse, warehouseId));
        if (includeCreate)
        {
            context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId));
        }
        if (includeEditView)
        {
            context.RolePermissions.AddRange(
                RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
                RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId));
        }
        if (includePost)
        {
            context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId));
        }
        await context.SaveChangesAsync();
        return (user.Id, username);
    }

    private sealed record PickerSeed(Guid TransferDraftId, Guid InactiveMaterialDraftId, Guid SourceMaterialId,
        string SearchTerm, string InactiveSearchTerm, Guid SourceWarehouseId, Guid AdjustmentDraftId,
        Guid SourceCapabilityId, Guid OtherMaterialId);

    private sealed class OperationCapabilitiesWebAppFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Database", connectionString);
            builder.UseSetting("Jwt:Secret", IntegrationTestWebAppFactory.JwtSecret);
            builder.UseSetting("Jwt:Issuer", IntegrationTestWebAppFactory.JwtIssuer);
            builder.UseSetting("Jwt:Audience", IntegrationTestWebAppFactory.JwtAudience);
            builder.UseSetting("Jwt:ExpirationInMinutes", "60");
            builder.UseSetting("AllowedHosts", "localhost;127.0.0.1");
            builder.UseSetting("AttachmentStorage:Local:RootPath",
                Path.Combine(Path.GetTempPath(), $"eiams-picker-attachments-{Guid.NewGuid():N}"));
            builder.UseSetting("AttachmentStorage:MalwareScan:Policy", "Disabled");
            builder.UseSetting("WarehouseCapabilityMigration:UseOperationCapabilities", "true");
        }

    }
}
