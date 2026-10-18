using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Posting;
using Domain.Assets;
using Domain.AuditLogs;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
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
using SharedKernel;

namespace IntegrationTests.M4;

/// <summary>
/// B1 regression: POST /warehouse-documents/complete-draft with per-unit <c>assetInputs</c> used to
/// fail with HTTP 500. The audit interceptor creates an <c>AuditLog</c> header whose EntityType is
/// the registry name <c>DocumentLineAssetInput</c>, and <c>AuditLog.Create</c> rejects any name not
/// in <c>KnownAuditEntityTypes.All</c>. Because that name was missing, every SaveChanges that
/// captured an asset input threw <c>AuditLogs.EntityTypeInvalid</c> and the endpoint surfaced a
/// SERVER_FAILURE. These tests pin the whole path: draft capture must succeed, be audited under its
/// own canonical name, and the captured units must still become one Asset each at post.
/// </summary>
public sealed class CompleteDraftAssetInputApiTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CompleteDraftAssetInputApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task CompleteDraft_WithAssetInputs_ShouldSucceedAndAuditEachCapturedIdentity()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        AssetInputSeed seed = await SeedAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Receiving",
            lines = new[]
            {
                new
                {
                    materialId = seed.AssetMaterialId,
                    quantity = 2m,
                    unitId = seed.UnitId,
                    assetInputs = new[]
                    {
                        new { serialNumber = "SN-B1-1" },
                        new { serialNumber = "SN-B1-2" }
                    }
                }
            },
            receivingInfo = new { supplierPartyId = seed.SupplierId, supplierInvoiceRef = (string?)null }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ReadJsonAsync(response);
        Guid documentId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        List<DocumentLineAssetInput> inputs = await context.DocumentLineAssetInputs.AsNoTracking()
            .Where(input => input.DocumentId == documentId)
            .ToListAsync();
        inputs.Count.ShouldBe(2);
        inputs.Select(input => input.SerialNumber).OrderBy(value => value)
            .ShouldBe(["SN-B1-1", "SN-B1-2"]);

        Guid[] inputIds = inputs.Select(input => input.Id).ToArray();
        List<AuditLog> headers = await context.AuditLogs.AsNoTracking()
            .Where(log => log.EntityType == "DocumentLineAssetInput" && inputIds.Contains(log.EntityId))
            .ToListAsync();
        headers.Count.ShouldBe(2);
        headers.ShouldAllBe(log =>
            log.AggregateType == "WarehouseDocument" && log.AggregateId == documentId);
    }

    [Fact]
    public async Task CompleteDraft_WithAssetInputs_ShouldCreateOneReceivedAssetPerCapturedUnitAtPost()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        AssetInputSeed seed = await SeedAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        string suffix = Guid.NewGuid().ToString("N")[..10];
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Receiving",
            lines = new[]
            {
                new
                {
                    materialId = seed.AssetMaterialId,
                    quantity = 2m,
                    unitId = seed.UnitId,
                    assetInputs = new[]
                    {
                        new { assetNumber = $"AST-{suffix}-1", serialNumber = "SN-B1-P1" },
                        new { assetNumber = $"AST-{suffix}-2", serialNumber = "SN-B1-P2" }
                    }
                }
            },
            receivingInfo = new { supplierPartyId = seed.SupplierId, supplierInvoiceRef = (string?)null }
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ReadJsonAsync(response);
        Guid documentId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await SubmitWithSignedOriginalAsync(documentId, userId, suffix);

        Guid assetLineId;
        int rowVersion;
        await using (AsyncServiceScope readScope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext readContext = readScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            assetLineId = await readContext.DocumentLines.AsNoTracking()
                .Where(line => line.DocumentId == documentId)
                .Select(line => line.Id)
                .SingleAsync();
            rowVersion = await readContext.WarehouseDocuments.AsNoTracking()
                .Where(document => document.Id == documentId)
                .Select(document => document.RowVersion)
                .SingleAsync();
        }

        Result<PostingOutcome> posted;
        await using (AsyncServiceScope postScope = factory.Services.CreateAsyncScope())
        {
            IDocumentPostingCoordinator coordinator = postScope.ServiceProvider
                .GetRequiredService<IDocumentPostingCoordinator>();
            posted = await coordinator.PostAsync(documentId, rowVersion, userId, CancellationToken.None);
        }
        posted.IsSuccess.ShouldBeTrue(posted.Error?.Description);

        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        List<Asset> assets = await context.Assets.AsNoTracking()
            .Where(asset => asset.ReceiptLineId == assetLineId)
            .ToListAsync();
        assets.Count.ShouldBe(2);
        assets.Select(asset => asset.SerialNumber).OrderBy(value => value)
            .ShouldBe(["SN-B1-P1", "SN-B1-P2"]);
        assets.Select(asset => asset.AssetNumber).OrderBy(value => value)
            .ShouldBe([$"AST-{suffix}-1", $"AST-{suffix}-2"]);

        Guid[] assetIds = assets.Select(asset => asset.Id).ToArray();
        (await context.AssetMovementHistories.CountAsync(history =>
            assetIds.Contains(history.AssetId) && history.MovementType == AssetMovementType.Received))
            .ShouldBe(2);
    }

    private async Task SubmitWithSignedOriginalAsync(Guid documentId, Guid userId, string suffix)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(item => item.Id == documentId);
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), documentId, AttachmentType.SignedOriginal, $"b1/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, userId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", 2026).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
    }

    private async Task<AssetInputSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var assetMaterialId = Guid.NewGuid();

        context.Organizations.Add(Organization.Create(organizationId, $"B1 org {suffix}", $"B1O{suffix}"));
        context.Sites.Add(Site.Create(siteId, organizationId, $"B1 site {suffix}", $"B1S{suffix}", null));
        context.Warehouses.Add(Warehouse.Create(
            warehouseId, siteId, $"B1 warehouse {suffix}", $"B1W{suffix}", "Main", true));
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, $"B1 domain {suffix}", $"B1D{suffix}"));
        context.MaterialCategories.Add(MaterialCategory.Create(
            categoryId, domainId, null, $"B1 category {suffix}", $"B1C{suffix}"));
        context.MaterialFamilies.Add(MaterialFamily.Create(
            familyId, categoryId, $"B1 family {suffix}", $"B1F{suffix}"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, $"B1 unit {suffix}", $"B1U{suffix}", "Count"));
        context.Materials.Add(Material.Create(
            assetMaterialId, familyId, unitId, $"B1 asset {suffix}", null, $"B1M{suffix}",
            MaterialKind.Asset, TrackingType.Serial, false, null));
        var supplier = ExternalParty.Create(
            Guid.NewGuid(), $"B1 supplier {suffix}", $"B1SUP{suffix}", null, null);
        context.ExternalParties.Add(supplier);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouseId, domainId);
        context.WarehouseCapabilities.Add(capability);
        context.WarehouseCapabilityOperations.Add(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Receiving));
        await context.SaveChangesAsync();

        return new AssetInputSeed(warehouseId, unitId, assetMaterialId, supplier.Id);
    }

    private async Task GrantDocumentPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"B1 role {roleId:N}", "دور اختباري", null));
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

    private sealed record AssetInputSeed(
        Guid WarehouseId,
        Guid UnitId,
        Guid AssetMaterialId,
        Guid SupplierId);
}
