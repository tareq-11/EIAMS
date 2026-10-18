using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.ExternalParties;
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
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.M4;

/// <summary>
/// D-OPEN-02 (PRD §6.4): the cut-off date the opening inventory represents
/// travels on the complete-draft create command. Regression: earlier the field
/// could not be sent at all, so every Opening creation died with the raw
/// <c>ck_warehouse_documents_opening_as_of_date_required</c> CHECK constraint
/// as an HTTP 500.
/// </summary>
public sealed class CompleteDraftOpeningAsOfDateApiTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CompleteDraftOpeningAsOfDateApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task CompleteDraft_ShouldPersistOpeningAsOfDateOnTheCreatedOpeningDraft()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        OpeningDraftSeed seed = await SeedAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Opening",
            openingAsOfDate = "2026-05-01",
            lines = new[]
            {
                new { materialId = seed.MaterialId, quantity = 5m, unitId = seed.UnitId, openingType = "Initial" }
            }
        });

        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ReadJsonAsync(response);
        Guid documentId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument persisted = await context.WarehouseDocuments.AsNoTracking()
            .SingleAsync(document => document.Id == documentId);
        persisted.DocumentType.ShouldBe(DocumentType.Opening);
        persisted.DocumentStatus.ShouldBe(DocumentStatus.Draft);
        persisted.OpeningAsOfDate.ShouldBe(new DateOnly(2026, 5, 1));
    }

    [Fact]
    public async Task CompleteDraft_ShouldAnswerTheDomainValidationErrorInsteadOfAServerFailure_WhenOpeningAsOfDateIsMissing()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        OpeningDraftSeed seed = await SeedAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Opening",
            lines = new[]
            {
                new { materialId = seed.MaterialId, quantity = 5m, unitId = seed.UnitId, openingType = "Initial" }
            }
        });

        // The defect this guards against: an Npgsql 23514 CHECK-constraint
        // failure answering 500 SERVER_FAILURE. The rule is a request contract,
        // so it must answer the domain error, never a server failure.
        response.StatusCode.ShouldBe(
            HttpStatusCode.BadRequest,
            await response.Content.ReadAsStringAsync());
        string rawBody = await response.Content.ReadAsStringAsync();
        rawBody.ShouldNotContain("SERVER_FAILURE");

        using var body = JsonDocument.Parse(rawBody);
        JsonElement error = body.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("VALIDATION_GENERAL");
        string wireErrorCode = error.GetProperty("details").GetProperty("errors")[0]
            .GetProperty("code").GetString()!;
        wireErrorCode.ShouldBe("OpeningDocuments.OpeningAsOfDateRequired");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == seed.WarehouseId &&
            document.DocumentType == DocumentType.Opening)).ShouldBe(0);
    }

    [Fact]
    public async Task CompleteDraft_ShouldRejectAnAsOfDateOnANonOpeningDocument()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        OpeningDraftSeed seed = await SeedAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Receiving",
            openingAsOfDate = "2026-05-01",
            lines = new[]
            {
                new { materialId = seed.MaterialId, quantity = 5m, unitId = seed.UnitId }
            },
            receivingInfo = new { supplierPartyId = seed.SupplierId, supplierInvoiceRef = (string?)null }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ReadJsonAsync(response);
        body.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("VALIDATION_GENERAL");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == seed.WarehouseId)).ShouldBe(0);
    }

    private async Task<OpeningDraftSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Opening org {suffix}", $"OO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Opening site {suffix}", $"OS{suffix}", null);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Opening warehouse {suffix}", $"OW{suffix}", "Test", true);
        var materialDomain = MaterialDomain.Create(Guid.NewGuid(), $"Opening domain {suffix}", $"OD{suffix}");
        var category = MaterialCategory.Create(
            Guid.NewGuid(), materialDomain.Id, null, $"Opening category {suffix}", $"OC{suffix}");
        var family = MaterialFamily.Create(
            Guid.NewGuid(), category.Id, $"Opening family {suffix}", $"OF{suffix}");
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Opening unit {suffix}", $"ou{suffix}", "Count");
        var material = Material.Create(
            Guid.NewGuid(), family.Id, unit.Id, $"Opening material {suffix}", null, $"OM{suffix}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        var supplier = ExternalParty.Create(
            Guid.NewGuid(), $"Opening supplier {suffix}", $"OSUP{suffix}", null, null);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, materialDomain.Id);
        context.AddRange(organization, site, warehouse, materialDomain, category, family, unit, material, supplier, capability);
        context.WarehouseCapabilityOperations.Add(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Opening));
        context.WarehouseCapabilityOperations.Add(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Receiving));
        await context.SaveChangesAsync();
        return new OpeningDraftSeed(warehouse.Id, material.Id, unit.Id, supplier.Id);
    }

    private async Task GrantDocumentPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Opening as-of role {roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId));
        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private sealed record OpeningDraftSeed(
        Guid WarehouseId,
        Guid MaterialId,
        Guid UnitId,
        Guid SupplierId);
}
