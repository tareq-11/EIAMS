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

        // The generic document routes must not bypass the specialized adjustment guard.
        HttpResponseMessage genericDocumentAdjustment = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Adjustment"
        });
        genericDocumentAdjustment.StatusCode.ShouldBe(HttpStatusCode.Forbidden,
            await genericDocumentAdjustment.Content.ReadAsStringAsync());

        HttpResponseMessage completeDraftAdjustment = await HttpClient.PostAsJsonAsync(
            "warehouse-documents/complete-draft", new
            {
                warehouseId = seed.WarehouseId,
                documentType = "Adjustment",
                lines = new[]
                {
                    new { materialId = seed.MaterialId, difference = 1m, unitId = seed.UnitOfMeasureId }
                },
                adjustmentInfo = new { adjustmentKind = "DirectCorrection", reason = "Keeper attempt" }
            });
        completeDraftAdjustment.StatusCode.ShouldBe(HttpStatusCode.Forbidden,
            await completeDraftAdjustment.Content.ReadAsStringAsync());
        (await CountAdjustmentDocumentsAsync(seed.WarehouseId)).ShouldBe(0);

        // Ordinary document creation remains available to the keeper without document.post.
        HttpResponseMessage receiving = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Receiving"
        });
        receiving.StatusCode.ShouldBe(HttpStatusCode.Created, await receiving.Content.ReadAsStringAsync());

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

        // The caller has document.create but lacks the globally required document.post;
        // operation permission takes precedence over the count resource lookup.
        Guid countId = await SeedClosedCountAsync(seed);
        HttpResponseMessage fromCount = await HttpClient.PostAsync(
            $"inventory-counts/{countId}/adjustment", content: null);
        fromCount.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await fromCount.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(fromCount)).ShouldBe(ForbiddenErrorCode);

        WarehouseDocument draft = await SeedDraftAdjustmentAsync(seed);

        // Reads stay open to the keeper (document.view).
        HttpResponseMessage list = await HttpClient.GetAsync("adjustments");
        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());

        HttpResponseMessage detail = await HttpClient.GetAsync($"adjustments/{draft.Id}");
        detail.StatusCode.ShouldBe(HttpStatusCode.OK, await detail.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PostOnlyRole_ShouldNotCreateAdjustmentThroughGenericRoutes()
    {
        SeedData seed = await SeedAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid roleId = await CreatePostOnlyRoleAndAssignAsync(userId, seed.WarehouseId);
        roleId.ShouldNotBe(Guid.Empty);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage generic = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Adjustment"
        });
        generic.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await generic.Content.ReadAsStringAsync());

        HttpResponseMessage complete = await HttpClient.PostAsJsonAsync("warehouse-documents/complete-draft", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Adjustment",
            lines = new[] { new { materialId = seed.MaterialId, difference = 1m, unitId = seed.UnitOfMeasureId } },
            adjustmentInfo = new { adjustmentKind = "DirectCorrection", reason = "Post-only attempt" }
        });
        complete.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await complete.Content.ReadAsStringAsync());
        HttpResponseMessage missingCount = await HttpClient.PostAsync(
            $"inventory-counts/{Guid.NewGuid()}/adjustment", content: null);
        missingCount.StatusCode.ShouldBe(HttpStatusCode.Forbidden,
            await missingCount.Content.ReadAsStringAsync());
        (await CountAdjustmentDocumentsAsync(seed.WarehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task ManagerWithGlobalPermissionsButOutsideWarehouse_ShouldGetResourceNotFound()
    {
        SeedData seed = await SeedAsync();
        Guid otherWarehouseId = await CreateSecondaryWarehouseAsync(seed.WarehouseId);
        (Guid managerId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, otherWarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage generic = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Adjustment"
        });
        generic.StatusCode.ShouldBe(HttpStatusCode.NotFound, await generic.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(generic)).ShouldBe("WAREHOUSES_NOT_FOUND");
        var missingWarehouseId = Guid.NewGuid();
        HttpResponseMessage missingWarehouse = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = missingWarehouseId,
            documentType = "Adjustment"
        });
        missingWarehouse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadErrorCodeAsync(missingWarehouse)).ShouldBe("WAREHOUSES_NOT_FOUND");
        using var outOfScopeBody = JsonDocument.Parse(await generic.Content.ReadAsStringAsync());
        using var missingWarehouseBody = JsonDocument.Parse(await missingWarehouse.Content.ReadAsStringAsync());
        JsonElement outOfScopeError = outOfScopeBody.RootElement.GetProperty("error");
        JsonElement missingWarehouseError = missingWarehouseBody.RootElement.GetProperty("error");
        outOfScopeError.EnumerateObject().Select(property => property.Name).Order().ToArray()
            .ShouldBe(missingWarehouseError.EnumerateObject().Select(property => property.Name).Order().ToArray());
        outOfScopeError.GetProperty("message").GetString()!.Replace(seed.WarehouseId.ToString(), "{warehouseId}")
            .ShouldBe(missingWarehouseError.GetProperty("message").GetString()!
                .Replace(missingWarehouseId.ToString(), "{warehouseId}"));

        HttpResponseMessage specialized = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Out-of-scope attempt",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });
        specialized.StatusCode.ShouldBe(HttpStatusCode.NotFound,
            await specialized.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(specialized)).ShouldBe("WAREHOUSES_NOT_FOUND");

        Guid countId = await SeedClosedCountAsync(seed);
        HttpResponseMessage fromCount = await HttpClient.PostAsync(
            $"inventory-counts/{countId}/adjustment", content: null);
        HttpResponseMessage missingCount = await HttpClient.PostAsync(
            $"inventory-counts/{Guid.NewGuid()}/adjustment", content: null);
        fromCount.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missingCount.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadErrorCodeAsync(fromCount)).ShouldBe(CountNotFoundErrorCode);
        (await ReadErrorCodeAsync(missingCount)).ShouldBe(CountNotFoundErrorCode);

        using var existingBody = JsonDocument.Parse(await fromCount.Content.ReadAsStringAsync());
        using var unknownBody = JsonDocument.Parse(await missingCount.Content.ReadAsStringAsync());
        JsonElement existingError = existingBody.RootElement.GetProperty("error");
        JsonElement unknownError = unknownBody.RootElement.GetProperty("error");
        existingError.EnumerateObject().Select(property => property.Name).Order().ToArray()
            .ShouldBe(unknownError.EnumerateObject().Select(property => property.Name).Order().ToArray());
        existingError.GetProperty("message").GetString()
            .ShouldBe(unknownError.GetProperty("message").GetString());

        (await CountAdjustmentDocumentsAsync(seed.WarehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task GenericCreate_ShouldReplaySameResource_AndRejectChangedBodyOrActor()
    {
        SeedData seed = await SeedAsync();
        (Guid managerId, AccessTokens managerTokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(managerTokens.AccessToken);
        var key = Guid.NewGuid();

        using HttpResponseMessage first = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        using HttpResponseMessage replay = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync());
        replay.StatusCode.ShouldBe(HttpStatusCode.Created, await replay.Content.ReadAsStringAsync());
        Guid firstId = await ReadCreatedIdAsync(first);
        (await ReadCreatedIdAsync(replay)).ShouldBe(firstId);
        replay.Headers.Location.ShouldBe(first.Headers.Location);

        using HttpResponseMessage differentOperation = await PostCompleteDraftWithKeyAsync(
            seed, key);
        differentOperation.StatusCode.ShouldBe(HttpStatusCode.Conflict,
            await differentOperation.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(differentOperation)).ShouldBe("IDEMPOTENCY_KEY_REUSED");

        using HttpResponseMessage changedBody = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Transfer", key);
        changedBody.StatusCode.ShouldBe(HttpStatusCode.Conflict,
            await changedBody.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(changedBody)).ShouldBe("IDEMPOTENCY_KEY_REUSED");

        (Guid otherManagerId, AccessTokens otherManagerTokens) = await RegisterAndLoginAsync();
        await AssignAsync(otherManagerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(otherManagerTokens.AccessToken);
        using HttpResponseMessage otherActor = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        otherActor.StatusCode.ShouldBe(HttpStatusCode.Conflict,
            await otherActor.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(otherActor)).ShouldBe("IDEMPOTENCY_KEY_REUSED");

        await CreatePostOnlyRoleAndAssignAsync(managerId, seed.WarehouseId);
        Authenticate(managerTokens.AccessToken);
        using HttpResponseMessage afterPermissionRevoked = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        afterPermissionRevoked.StatusCode.ShouldBe(HttpStatusCode.Forbidden,
            await afterPermissionRevoked.Content.ReadAsStringAsync());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.Id == firstId)).ShouldBe(1);
        (await context.IdempotencyRecords.CountAsync(record => record.Key == key)).ShouldBe(1);
    }

    [Fact]
    public async Task GenericCreate_ConcurrentRequestsWithSameKey_ShouldCreateOneDocument()
    {
        SeedData seed = await SeedAsync();
        (Guid managerId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        var key = Guid.NewGuid();

        HttpResponseMessage[] responses = await Task.WhenAll(
            PostWarehouseDocumentAsync(seed.WarehouseId, "Receiving", key),
            PostWarehouseDocumentAsync(seed.WarehouseId, "Receiving", key));
        using HttpResponseMessage first = responses[0];
        using HttpResponseMessage second = responses[1];
        responses.Select(response => response.StatusCode)
            .ShouldAllBe(status => status == HttpStatusCode.Created,
                string.Join(" | ", await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()))));
        Guid[] ids = await Task.WhenAll(responses.Select(ReadCreatedIdAsync));
        ids.Distinct().Count().ShouldBe(1);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.Id == ids[0])).ShouldBe(1);
        (await context.IdempotencyRecords.CountAsync(record => record.Key == key)).ShouldBe(1);
    }

    [Fact]
    public async Task GenericCreate_FailedCreation_ShouldNotPersistIdempotencyResult()
    {
        SeedData seed = await SeedAsync();
        (Guid managerId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        var key = Guid.NewGuid();
        await SetWarehouseStatusAsync(seed.WarehouseId, Status.Inactive);

        using HttpResponseMessage failed = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        failed.IsSuccessStatusCode.ShouldBeFalse();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await context.IdempotencyRecords.CountAsync(record => record.Key == key)).ShouldBe(0);
            (await context.WarehouseDocuments.CountAsync(document =>
                document.WarehouseId == seed.WarehouseId && document.DocumentType == DocumentType.Receiving)).ShouldBe(0);
        }

        await SetWarehouseStatusAsync(seed.WarehouseId, Status.Active);
        using HttpResponseMessage retry = await PostWarehouseDocumentAsync(
            seed.WarehouseId, "Receiving", key);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GenericCreate_InvalidIdempotencyHeader_ShouldReturnBadRequest()
    {
        SeedData seed = await SeedAsync();
        (Guid managerId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignAsync(managerId, WellKnownRoles.WarehouseManagerId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
        {
            Content = JsonContent.Create(new { warehouseId = seed.WarehouseId, documentType = "Receiving" })
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", "not-a-guid");
        using HttpResponseMessage response = await HttpClient.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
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

        HttpResponseMessage genericDocumentAdjustment = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = seed.WarehouseId,
            documentType = "Adjustment"
        });
        genericDocumentAdjustment.StatusCode.ShouldBe(HttpStatusCode.Created,
            await genericDocumentAdjustment.Content.ReadAsStringAsync());

        HttpResponseMessage completeDraftAdjustment = await HttpClient.PostAsJsonAsync(
            "warehouse-documents/complete-draft", new
            {
                warehouseId = seed.WarehouseId,
                documentType = "Adjustment",
                lines = new[]
                {
                    new { materialId = seed.MaterialId, difference = 1m, unitId = seed.UnitOfMeasureId }
                },
                adjustmentInfo = new { adjustmentKind = "DirectCorrection", reason = "Manager variance" }
            });
        completeDraftAdjustment.StatusCode.ShouldBe(HttpStatusCode.OK,
            await completeDraftAdjustment.Content.ReadAsStringAsync());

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

    private async Task<Guid> CreatePostOnlyRoleAndAssignAsync(Guid userId, Guid warehouseId)
    {
        var roleId = Guid.NewGuid();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.Roles.Add(Role.Create(roleId, $"M7 post-only {roleId:N}", "دور اختبار النشر", null));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
        return roleId;
    }

    private async Task<int> CountAdjustmentDocumentsAsync(Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == warehouseId && document.DocumentType == DocumentType.Adjustment);
    }

    private async Task<Guid> CreateSecondaryWarehouseAsync(Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse source = await context.Warehouses.SingleAsync(item => item.Id == warehouseId);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), source.SiteId, $"Scope test {Guid.NewGuid():N}",
            $"SCOPE-{Guid.NewGuid():N}"[..15], "Main", true);
        context.Warehouses.Add(warehouse);
        await context.SaveChangesAsync();
        return warehouse.Id;
    }

    private async Task SetWarehouseStatusAsync(Guid warehouseId, Status status)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse warehouse = await context.Warehouses.SingleAsync(item => item.Id == warehouseId);
        warehouse.SetStatus(status);
        await context.SaveChangesAsync();
    }

    private async Task<HttpResponseMessage> PostWarehouseDocumentAsync(
        Guid warehouseId,
        string documentType,
        Guid idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
        {
            Content = JsonContent.Create(new { warehouseId, documentType })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString("D"));
        return await HttpClient.SendAsync(request);
    }

    private async Task<HttpResponseMessage> PostCompleteDraftWithKeyAsync(SeedData seed, Guid idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents/complete-draft")
        {
            Content = JsonContent.Create(new
            {
                warehouseId = seed.WarehouseId,
                documentType = "Adjustment",
                lines = new[]
                {
                    new { materialId = seed.MaterialId, difference = 1m, unitId = seed.UnitOfMeasureId }
                },
                adjustmentInfo = new { adjustmentKind = "DirectCorrection", reason = "Idempotency operation collision" }
            })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString("D"));
        return await HttpClient.SendAsync(request);
    }

    private static async Task<Guid> ReadCreatedIdAsync(HttpResponseMessage response)
    {
        ApiEnvelope<ResourceIdDto>? envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        envelope.ShouldNotBeNull();
        return envelope.Data.Id;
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
