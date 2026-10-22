using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.Organizations;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.Users;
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
/// D-ADJ-01 manager-only adjustment writes: keepers hold document.create and document.update but
/// never document.post, so every adjustment write now requires the create/update code AND the
/// manager marker document.post. Keeper READ access (list, detail) must be preserved.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class AdjustmentManagerOnlyApiTests : BaseIntegrationTest
{
    private const string ForbiddenErrorCode = "WAREHOUSE_DOCUMENTS_FORBIDDEN";
    private const string CountNotFoundErrorCode = "INVENTORY_COUNTS_NOT_FOUND";

    private readonly IntegrationTestWebAppFactory factory;

    public AdjustmentManagerOnlyApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task Keeper_Should_Get403_WhenCreatingAdjustments_AndStillRead()
    {
        // Arrange: the seeded keeper role (document.create + update, no post) at warehouse scope.
        SeedData seed = await SeedAsync();
        (Guid keeperId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(keeperId, WellKnownRoles.WarehouseKeeperId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage generic = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Keeper attempt",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });
        generic.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await generic.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(generic)).ShouldBe(ForbiddenErrorCode);

        HttpResponseMessage disposal = await HttpClient.PostAsJsonAsync("adjustments/disposals", new
        {
            warehouseId = seed.WarehouseId,
            assetIds = new[] { Guid.NewGuid() },
            reason = "Keeper attempt"
        });
        disposal.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await disposal.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(disposal)).ShouldBe(ForbiddenErrorCode);

        // A closed count exists, but the from-count path stays concealed (existing behaviour):
        // without document.post the caller gets the count NotFound answer, not a 201.
        Guid countId = await SeedClosedCountAsync(seed);
        HttpResponseMessage fromCount = await HttpClient.PostAsync(
            $"inventory-counts/{countId}/adjustment", content: null);
        fromCount.StatusCode.ShouldBe(HttpStatusCode.NotFound, await fromCount.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(fromCount)).ShouldBe(CountNotFoundErrorCode);

        WarehouseDocument draft = await SeedDraftAdjustmentAsync(seed);

        // Reads stay open to the keeper (document.view).
        HttpResponseMessage list = await HttpClient.GetAsync("adjustments");
        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());

        HttpResponseMessage detail = await HttpClient.GetAsync($"adjustments/{draft.Id}");
        detail.StatusCode.ShouldBe(HttpStatusCode.OK, await detail.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Keeper_Should_Get403_WhenUpdatingDraft_OrMutatingLines()
    {
        SeedData seed = await SeedAsync();
        (Guid keeperId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(keeperId, WellKnownRoles.WarehouseKeeperId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        (WarehouseDocument draft, Guid lineId) = await SeedDraftAdjustmentWithLineAsync(seed);

        HttpResponseMessage update = await HttpClient.PutAsJsonAsync($"adjustments/{draft.Id}", new
        {
            rowVersion = draft.RowVersion,
            reason = "Keeper attempt",
            lines = Array.Empty<object>()
        });
        update.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await update.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(update)).ShouldBe(ForbiddenErrorCode);

        HttpResponseMessage add = await HttpClient.PostAsJsonAsync($"adjustments/{draft.Id}/lines", new
        {
            materialId = seed.MaterialId,
            difference = -1m,
            unitId = seed.UnitOfMeasureId,
            reason = "Keeper attempt",
            expectedRowVersion = draft.RowVersion
        });
        add.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await add.Content.ReadAsStringAsync());

        HttpResponseMessage mutate = await HttpClient.PutAsJsonAsync(
            $"adjustments/{draft.Id}/lines/{lineId}", new
            {
                difference = 2m,
                unitId = seed.UnitOfMeasureId,
                reason = "Keeper attempt",
                expectedRowVersion = draft.RowVersion
            });
        mutate.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await mutate.Content.ReadAsStringAsync());

        HttpResponseMessage remove = await HttpClient.DeleteAsync(
            $"adjustments/{draft.Id}/lines/{lineId}?expectedRowVersion={draft.RowVersion}");
        remove.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await remove.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Keeper_Should_GetForbidden_WhenPostingOrReversing()
    {
        SeedData seed = await SeedAsync();
        (Guid keeperId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(keeperId, WellKnownRoles.WarehouseKeeperId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        WarehouseDocument draft = await SeedDraftAdjustmentAsync(seed);

        HttpResponseMessage post = await HttpClient.PostAsJsonAsync(
            $"adjustments/{draft.Id}/post", new { rowVersion = draft.RowVersion });
        post.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await post.Content.ReadAsStringAsync());

        Guid postedId = await SeedPostedAdjustmentAsync(seed);
        HttpResponseMessage reverse = await HttpClient.PostAsJsonAsync(
            $"adjustments/{postedId}/reverse", new { reason = "Keeper attempt", rowVersion = 1 });
        reverse.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await reverse.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ManagerAtWarehouseScope_Should_StillCreateUpdatePostAndReverse()
    {
        SeedData seed = await SeedAsync();
        (Guid managerId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Create (Draft → 201 with detail).
        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Manager variance",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? created =
            await create.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        created.ShouldNotBeNull();
        Guid adjustmentId = created.Data.Id;

        // Update draft (PUT → 200).
        HttpResponseMessage update = await HttpClient.PutAsJsonAsync($"adjustments/{adjustmentId}", new
        {
            rowVersion = await ReadRowVersionAsync(adjustmentId),
            reason = "Manager variance v2",
            lines = Array.Empty<object>()
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        // Add a line (surplus avoids stock-dependency) → 201.
        HttpResponseMessage add = await HttpClient.PostAsJsonAsync($"adjustments/{adjustmentId}/lines", new
        {
            materialId = seed.MaterialId,
            difference = 2m,
            unitId = seed.UnitOfMeasureId,
            reason = "Surplus",
            expectedRowVersion = await ReadRowVersionAsync(adjustmentId)
        });
        add.StatusCode.ShouldBe(HttpStatusCode.Created, await add.Content.ReadAsStringAsync());

        // Post (Draft → Posted for adjustments, manager-only) → 200. The posting engine demands a
        // signed copy on the document, so seed one out of band after the HTTP line add.
        await SeedSignedCopyAsync(adjustmentId, managerId);
        HttpResponseMessage post = await HttpClient.PostAsJsonAsync(
            $"adjustments/{adjustmentId}/post",
            new { rowVersion = await ReadRowVersionAsync(adjustmentId) });
        post.StatusCode.ShouldBe(HttpStatusCode.OK, await post.Content.ReadAsStringAsync());

        // Reverse the posted adjustment → 201.
        HttpResponseMessage reverse = await HttpClient.PostAsJsonAsync(
            $"adjustments/{adjustmentId}/reverse",
            new { reason = "Wrong posting", rowVersion = await ReadRowVersionAsync(adjustmentId) });
        reverse.StatusCode.ShouldBe(HttpStatusCode.Created, await reverse.Content.ReadAsStringAsync());
    }

    private async Task<SeedData> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var userId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var unitOfMeasureId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();

        dbContext.Users.Add(User.Create(userId, $"m7-{suffix}@example.com", "M7", "Tester", "hash"));
        dbContext.Organizations.Add(Organization.Create(organizationId, $"Org {suffix}", $"O{suffix}"));
        dbContext.Sites.Add(Site.Create(siteId, organizationId, $"Site {suffix}", $"S{suffix}", null));
        dbContext.Warehouses.Add(Warehouse.Create(
            warehouseId, siteId, $"Warehouse {suffix}", $"W{suffix}", "Main", true));
        dbContext.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitOfMeasureId, $"Piece {suffix}", $"P{suffix}", "Count"));
        dbContext.MaterialDomains.Add(MaterialDomain.Create(domainId, $"Domain {suffix}", $"D{suffix}"));
        dbContext.MaterialCategories.Add(MaterialCategory.Create(
            categoryId, domainId, null, $"Category {suffix}", $"C{suffix}"));
        dbContext.MaterialFamilies.Add(MaterialFamily.Create(
            familyId, categoryId, $"Family {suffix}", $"F{suffix}"));
        dbContext.Materials.Add(Material.Create(
            materialId, familyId, unitOfMeasureId, $"Material {suffix}", null, $"M{suffix}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null));

        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouseId, domainId);
        dbContext.WarehouseCapabilities.Add(capability);
        dbContext.WarehouseCapabilityOperations.AddRange(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Adjustment),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count));

        await dbContext.SaveChangesAsync();
        return new SeedData(userId, warehouseId, unitOfMeasureId, materialId);
    }

    private async Task AssignAsync(Guid userId, Guid roleId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(
            UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task<Guid> SeedClosedCountAsync(SeedData seed)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), seed.WarehouseId, seed.PlannerUserId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Unplanned audit sweep").Value;
        InventoryCountLine line = InventoryCountLine.Create(
            Guid.NewGuid(), count.Id, seed.MaterialId, null, 1m).Value;
        line.RecordActual(2m);
        dbContext.InventoryCounts.Add(count);
        dbContext.InventoryCountLines.Add(line);
        await dbContext.SaveChangesAsync();
        count.Start(now).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        count.Complete(now, true).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        count.Close(now, true).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        return count.Id;
    }

    private async Task<WarehouseDocument> SeedDraftAdjustmentAsync(SeedData seed)
    {
        (WarehouseDocument draft, Guid _) = await SeedDraftAdjustmentWithLineAsync(seed, withLine: false);
        return draft;
    }

    private async Task<(WarehouseDocument Draft, Guid LineId)> SeedDraftAdjustmentWithLineAsync(
        SeedData seed,
        bool withLine = true)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var draft = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, DocumentType.Adjustment, $"SYS-{Guid.NewGuid():N}"[..15]);
        context.WarehouseDocuments.Add(draft);
        context.InventoryAdjustments.Add(
            InventoryAdjustment.Create(draft.Id, null, AdjustmentKind.DirectCorrection, "Variance").Value);

        var lineId = Guid.NewGuid();
        if (withLine)
        {
            Material material = await context.Materials.SingleAsync(item => item.Id == seed.MaterialId);
            context.DocumentLines.Add(DocumentLine.Create(
                lineId, draft.Id, seed.MaterialId, DocumentLineType.Normal,
                2m, seed.UnitOfMeasureId, 2m, null, null, null,
                provenance: DocumentLineProvenance.Create(
                    material.CatalogVersion, material.MaterialKind, material.TrackingType,
                    material.BaseUnitId).Value).Value);
            context.AdjustmentLines.Add(
                AdjustmentLine.Create(lineId, draft.Id, -2m, "Variance").Value);
        }

        await context.SaveChangesAsync();
        return (draft, lineId);
    }

    private async Task<Guid> SeedPostedAdjustmentAsync(SeedData seed)
    {
        (WarehouseDocument draft, Guid _) = await SeedDraftAdjustmentWithLineAsync(seed);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), draft.Id, AttachmentType.SignedOriginal, $"m7/{suffix}.pdf",
            $"{suffix}.pdf", "application/pdf", 1, suffix, seed.PlannerUserId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(item => item.Id == draft.Id);
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.MarkPosted(seed.PlannerUserId, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        return draft.Id;
    }

    private async Task SeedSignedCopyAsync(Guid adjustmentId, Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), adjustmentId, AttachmentType.SignedOriginal, $"m7/{suffix}.pdf",
            $"{suffix}.pdf", "application/pdf", 1, suffix, userId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(
            item => item.Id == adjustmentId);
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
    }

    private async Task<int> ReadRowVersionAsync(Guid adjustmentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments
            .Where(document => document.Id == adjustmentId)
            .Select(document => document.RowVersion)
            .SingleAsync();
    }

    private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private sealed record SeedData(Guid PlannerUserId, Guid WarehouseId, Guid UnitOfMeasureId, Guid MaterialId);
    private sealed record ResourceIdDto(Guid Id);
}
