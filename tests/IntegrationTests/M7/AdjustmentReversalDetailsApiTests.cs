using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.InventoryBalances;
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
using SharedKernel;

namespace IntegrationTests.M7;

/// <summary>
/// F15: the reversal document created from a posted count-variance adjustment must be readable
/// through the adjustment read model, otherwise the compensating movement can never be posted
/// from the UI (the reversal page answers 404).
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class AdjustmentReversalDetailsApiTests : BaseIntegrationTest
{
    private const string ReversalReason = "Variance booked in error";
    private const string VarianceReason = "Two units damaged during counting";

    private readonly IntegrationTestWebAppFactory factory;

    public AdjustmentReversalDetailsApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task GetReversalAdjustment_ShouldReturnTheReversalProjection_AndMaskUnknownAndOutOfScopeIds()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        CountSeed seed = await SeedCountableWarehouseAsync();
        await GrantPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId,
            WellKnownDottedPermissions.DocumentViewId, WellKnownDottedPermissions.DocumentCreateId,
            WellKnownDottedPermissions.DocumentPostId, WellKnownDottedPermissions.DocumentReverseId);
        Authenticate(tokens.AccessToken);

        // plan -> start -> actuals -> variance reason -> complete -> close.
        Guid countId = await PlanCountAsync(seed);
        (await HttpClient.PostAsJsonAsync($"inventory-counts/{countId}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"inventory-counts/{countId}/lines/{lineId}/actual",
            new { actualQuantity = 7m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PutAsJsonAsync(
            $"inventory-counts/{countId}/lines/{lineId}/variance-reason",
            new { reason = VarianceReason, expectedRowVersion = 3 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"inventory-counts/{countId}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"inventory-counts/{countId}/close", new { expectedRowVersion = 5 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // The count adjustment endpoint creates the CountVariance draft document.
        HttpResponseMessage created = await HttpClient.PostAsync(
            $"inventory-counts/{countId}/adjustment", content: null);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using JsonDocument createdBody = await ParseAsync(created);
        Guid adjustmentId = createdBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // The posting flow requires a signed copy and a paper reference before Draft can post.
        await SeedPostingRequirementsAsync(adjustmentId, userId);
        int rowVersion = await GetDocumentRowVersionAsync(adjustmentId);
        HttpResponseMessage posted = await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{adjustmentId}/post", new { expectedRowVersion = rowVersion });
        posted.StatusCode.ShouldBe(HttpStatusCode.OK, await posted.Content.ReadAsStringAsync());

        // The reversal is the compensating document the UI navigates to.
        rowVersion = await GetDocumentRowVersionAsync(adjustmentId);
        HttpResponseMessage reversed = await HttpClient.PostAsJsonAsync(
            $"adjustments/{adjustmentId}/reverse", new { reason = ReversalReason, rowVersion });
        reversed.StatusCode.ShouldBe(HttpStatusCode.Created, await reversed.Content.ReadAsStringAsync());
        using JsonDocument reversedBody = await ParseAsync(reversed);
        Guid reversalId = reversedBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // The reversal is readable through the adjustment read model.
        HttpResponseMessage details = await HttpClient.GetAsync($"adjustments/{reversalId}");
        details.StatusCode.ShouldBe(HttpStatusCode.OK, await details.Content.ReadAsStringAsync());
        using JsonDocument detailsBody = await ParseAsync(details);
        JsonElement data = detailsBody.RootElement.GetProperty("data");
        data.GetProperty("id").GetGuid().ShouldBe(reversalId);
        data.GetProperty("purpose").GetString().ShouldBe("CountVariance");
        data.GetProperty("countId").GetGuid().ShouldBe(countId);
        data.GetProperty("status").GetString().ShouldBe("Draft");
        data.GetProperty("documentStatus").GetString().ShouldBe("Draft");
        // The reversal reason is only kept on the lifecycle evidence, not on the document.
        data.GetProperty("reason").GetString().ShouldBe(ReversalReason);
        data.GetProperty("warehouseId").GetGuid().ShouldBe(seed.WarehouseId);
        data.GetProperty("warehouseCode").GetString().ShouldBe(seed.WarehouseCode);
        data.GetProperty("systemReferenceNumber").GetString().ShouldNotBeNullOrWhiteSpace();
        data.GetProperty("rowVersion").GetInt32().ShouldBeGreaterThan(0);
        JsonElement reversalLines = data.GetProperty("lines");
        reversalLines.GetArrayLength().ShouldBe(1);
        JsonElement reversalLine = reversalLines.EnumerateArray().Single();
        reversalLine.GetProperty("materialId").GetGuid().ShouldBe(seed.MaterialId);
        reversalLine.GetProperty("quantity").GetDecimal().ShouldBe(2m);
        // The difference and the line reason come from the source adjustment's lines.
        reversalLine.GetProperty("difference").GetDecimal().ShouldBe(2m);
        reversalLine.GetProperty("reason").GetString().ShouldBe(VarianceReason);

        // The source adjustment still answers with its own projection.
        HttpResponseMessage sourceDetails = await HttpClient.GetAsync($"adjustments/{adjustmentId}");
        sourceDetails.StatusCode.ShouldBe(HttpStatusCode.OK, await sourceDetails.Content.ReadAsStringAsync());
        using JsonDocument sourceBody = await ParseAsync(sourceDetails);
        JsonElement source = sourceBody.RootElement.GetProperty("data");
        source.GetProperty("id").GetGuid().ShouldBe(adjustmentId);
        source.GetProperty("purpose").GetString().ShouldBe("CountVariance");
        source.GetProperty("countId").GetGuid().ShouldBe(countId);
        source.GetProperty("status").GetString().ShouldBe("Posted");
        source.GetProperty("documentStatus").GetString().ShouldBe("Posted");
        source.GetProperty("reason").GetString().ShouldNotBeNullOrWhiteSpace();

        // An unknown id is still a 404.
        HttpResponseMessage unknown = await HttpClient.GetAsync($"adjustments/{Guid.NewGuid()}");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound, await unknown.Content.ReadAsStringAsync());

        // A caller outside the warehouse scope is masked as a 404, never a 403.
        (Guid otherUserId, AccessTokens otherTokens) = await RegisterAndLoginAsync();
        CountSeed otherSeed = await SeedCountableWarehouseAsync();
        await GrantPermissionsAsync(otherUserId, otherSeed.WarehouseId, WellKnownDottedPermissions.DocumentViewId);
        Authenticate(otherTokens.AccessToken);
        HttpResponseMessage outOfScope = await HttpClient.GetAsync($"adjustments/{reversalId}");
        outOfScope.StatusCode.ShouldBe(HttpStatusCode.NotFound, await outOfScope.Content.ReadAsStringAsync());
    }

    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

    private async Task<Guid> PlanCountAsync(CountSeed seed)
    {
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            freezePolicyReason = (string?)null
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ParseAsync(response);
        return body.RootElement.GetProperty("data").GetProperty("id").GetGuid();
    }

    private async Task<Guid> GetLineIdAsync(Guid countId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.InventoryCountLines.AsNoTracking()
            .Where(item => item.CountId == countId)
            .Select(item => item.Id)
            .SingleAsync();
    }

    private async Task SeedPostingRequirementsAsync(Guid documentId, Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), documentId,
            AttachmentType.SignedOriginal, $"m7/reversal/{suffix}.pdf", $"{suffix}.pdf", "application/pdf",
            1, suffix, userId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(item => item.Id == documentId);
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
    }

    private async Task<int> GetDocumentRowVersionAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments.AsNoTracking()
            .Where(item => item.Id == documentId)
            .Select(item => item.RowVersion)
            .SingleAsync();
    }

    private async Task GrantPermissionsAsync(Guid userId, Guid warehouseId, params Guid[] permissionIds)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 reversal role {roleId:N}", "دور اختبار عكس التسوية", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(permissionIds.Select(permissionId => RolePermission.Create(roleId, permissionId)));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task<CountSeed> SeedCountableWarehouseAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Reversal Org {suffix}", $"RO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Reversal Site {suffix}", $"RS{suffix}", null);
        var warehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Reversal Warehouse {suffix}", $"RW{suffix}", "Main", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Reversal Unit {suffix}", $"RU{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Reversal Domain {suffix}", $"RD{suffix}");
        var category = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Reversal Category {suffix}", $"RC{suffix}");
        var family = MaterialFamily.Create(Guid.NewGuid(), category.Id, $"Reversal Family {suffix}", $"RF{suffix}");
        var material = Material.Create(Guid.NewGuid(), family.Id, unit.Id, $"Reversal Material {suffix}", null,
            $"RM{suffix}", MaterialKind.Consumable, TrackingType.Quantity, false, null);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
        context.AddRange(organization, site, warehouse, unit, domain, category, family, material, capability,
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Opening),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Adjustment));
        var balance = InventoryBalance.CreateZero(Guid.NewGuid(), warehouse.Id, material.Id, DateTime.UtcNow);
        balance.SetQuantity(5m, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
        context.Add(balance);
        await context.SaveChangesAsync();
        return new CountSeed(warehouse.Id, warehouse.Code, material.Id);
    }

    private sealed record CountSeed(Guid WarehouseId, string WarehouseCode, Guid MaterialId);
}
