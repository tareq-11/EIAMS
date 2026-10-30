using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryBalances;
using Domain.InventoryCounts;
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
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Infrastructure.Warehouses;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SharedKernel;

namespace IntegrationTests.M7;

/// <summary>
/// Backend contract acceptance tests for the inventory-count module (task IC-BE-1): planning with
/// all three freeze policies, freeze-policy change while Planned, count.enter-authorised variance
/// reasons, settlement visibility, zero-balance membership, actuals locked to InProgress,
/// cross-warehouse listing, and the asset-variance refusal - plus one end-to-end flow that
/// corrects the balance through a posted CountVariance adjustment.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryCountContractApiTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryCountContractApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task MaterialDomainCountStart_ShouldRecheckGrantAndActiveWarehouse_WhenInventoryIsEmptyInCapabilityMode()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId, balanceQuantity: 0m);
        await RemoveInventoryBalanceAsync(seed.WarehouseId, seed.MaterialId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId,
            WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId);
        Guid materialDomainId = await GetMaterialDomainIdAsync(seed.MaterialId);
        await SetWarehouseCanHoldStockAsync(seed.WarehouseId, false);

        await using WebApplicationFactory<Program> capabilityFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("WarehouseCapabilityMigration:UseOperationCapabilities", "true");
            builder.ConfigureTestServices(services =>
            {
                ServiceDescriptor? preflight = services.FirstOrDefault(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService) &&
                    descriptor.ImplementationType == typeof(WarehouseCapabilityMigrationPreflight));
                if (preflight is not null)
                {
                    services.Remove(preflight);
                }
            });
        });
        using HttpClient capabilityClient = capabilityFactory.CreateClient();
        capabilityClient.BaseAddress = new Uri("http://localhost/api/v1/");
        capabilityClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        HttpResponseMessage plan = await capabilityClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "MaterialDomain",
            materialDomainId,
            materialIds = Array.Empty<Guid>(),
            freezePolicy = "SoftFreeze",
            freezePolicyReason = (string?)null
        });
        plan.StatusCode.ShouldBe(HttpStatusCode.Created, await plan.Content.ReadAsStringAsync());
        using JsonDocument planBody = await ParseAsync(plan);
        Guid countId = planBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await SetCountCapabilityAsync(seed.WarehouseId, materialDomainId, enabled: false);
        HttpResponseMessage revokedStart = await capabilityClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/start", new { expectedRowVersion = 1 });
        revokedStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetErrorCodeAsync(revokedStart)).ShouldBe("WAREHOUSE_CAPABILITY_OPERATIONS_OPERATION_NOT_GRANTED");
        (await ReadCountStatusAsync(countId)).ShouldBe(InventoryCountStatus.Planned);

        await SetCountCapabilityAsync(seed.WarehouseId, materialDomainId, enabled: true);
        await SetWarehouseStatusAsync(seed.WarehouseId, Status.Inactive);
        HttpResponseMessage inactiveStart = await capabilityClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/start", new { expectedRowVersion = 1 });
        inactiveStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetErrorCodeAsync(inactiveStart)).ShouldBe("WAREHOUSES_INACTIVE");
        (await ReadCountStatusAsync(countId)).ShouldBe(InventoryCountStatus.Planned);

        await SetWarehouseStatusAsync(seed.WarehouseId, Status.Active);
        HttpResponseMessage allowedStart = await capabilityClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/start", new { expectedRowVersion = 1 });
        allowedStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await allowedStart.Content.ReadAsStringAsync());
        (await GetErrorCodeAsync(allowedStart)).ShouldBe("INVENTORY_COUNTS_SNAPSHOT_EMPTY");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryCountLines.CountAsync(item => item.CountId == countId)).ShouldBe(0);
        (await ReadCountStatusAsync(countId)).ShouldBe(InventoryCountStatus.Planned);
    }

    [Fact]
    public async Task MaterialDomainCountStart_ShouldPreserveCompatibilityMode_WhenCountOperationIsNotGranted()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId, balanceQuantity: 0m);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId,
            WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId);
        Guid materialDomainId = await GetMaterialDomainIdAsync(seed.MaterialId);
        await RemoveInventoryBalanceAsync(seed.WarehouseId, seed.MaterialId);
        await SetCountCapabilityAsync(seed.WarehouseId, materialDomainId, enabled: false);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage plan = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "MaterialDomain",
            materialDomainId,
            materialIds = Array.Empty<Guid>(),
            freezePolicy = "SoftFreeze",
            freezePolicyReason = (string?)null
        });
        plan.StatusCode.ShouldBe(HttpStatusCode.Created, await plan.Content.ReadAsStringAsync());
        using JsonDocument planBody = await ParseAsync(plan);
        Guid countId = planBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        HttpResponseMessage start = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/start", new { expectedRowVersion = 1 });

        start.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await start.Content.ReadAsStringAsync());
        (await GetErrorCodeAsync(start)).ShouldBe("INVENTORY_COUNTS_SNAPSHOT_EMPTY");
        (await ReadCountStatusAsync(countId)).ShouldBe(InventoryCountStatus.Planned);
    }

    [Fact]
    public async Task Actuals_ShouldBeRejectedWhileCompleted()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);

        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 7m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        // The count found 7 against a snapshot of 5, so the line is a variance line and it
        // needs its reason before the count can be completed.
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Counted two more than the book", expectedRowVersion = 3 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A10: actuals are writable only while InProgress; a Completed count rejects the write.
        HttpResponseMessage lateActual = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 9m, expectedRowVersion = 5 });
        lateActual.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await lateActual.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The lifecycle table in docs/inventory-count/requirement-and-mechanism.md requires every
    /// variance line to carry its reason before the count is COMPLETED (the Close transition
    /// keeps the same gate as a safety net, because a reason may still be cleared while the
    /// count is Completed).
    /// </summary>
    [Fact]
    public async Task Complete_ShouldBeRefused_WhenAVarianceLineHasNoReason()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 7m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The count found 7 against a snapshot of 5: a variance line with no reason yet.
        HttpResponseMessage refused = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/complete", new { expectedRowVersion = 3 });
        string refusedBody = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, refusedBody);
        refusedBody.ShouldContain("VARIANCE_REASONS_REQUIRED");

        // The reason is the only missing precondition: with it the same completion succeeds.
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Counted two more than the book", expectedRowVersion = 3 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// F-04: the variance-reason gate must not mask the transition error. A count that cannot
    /// be completed (here: aborted, with its unexplained variance line still in place) reports
    /// INVALID_TRANSITION, not VARIANCE_REASONS_REQUIRED.
    /// </summary>
    [Fact]
    public async Task Complete_ShouldReportTheTransitionError_WhenTheCountCannotBeCompleted()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId, WellKnownDottedPermissions.CountAbortId);
        Authenticate(tokens.AccessToken);
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 7m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The count is aborted while it still carries a variance line without a reason.
        (await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/cancel",
            new { expectedRowVersion = 3, reason = "Stock investigation suspended" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refused = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/complete", new { expectedRowVersion = 4 });
        string refusedBody = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, refusedBody);
        refusedBody.ShouldContain("INVALID_TRANSITION");
        refusedBody.ShouldNotContain("VARIANCE_REASONS_REQUIRED");
    }

    [Fact]
    public async Task VarianceReason_ShouldBeAuthorisedByCountEnter_NotCountComplete()
    {
        (Guid reviewerId, AccessTokens reviewerTokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(reviewerId);

        // A negative case: a reviewer holding count.complete without count.enter cannot set a reason.
        await GrantCountPermissionsAsync(reviewerId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountCompleteId);
        Authenticate(reviewerTokens.AccessToken);
        Guid countId = await SeedInProgressCountWithVarianceLineAsync(seed, reviewerId);
        Guid lineId = await GetLineIdAsync(countId);
        HttpResponseMessage forbidden = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Verified in the field", expectedRowVersion = 2 });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await forbidden.Content.ReadAsStringAsync());

        // The positive case: count.enter alone (plus view) is enough (A3).
        (Guid entryUserId, AccessTokens entryTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(entryUserId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountEnterId);
        Authenticate(entryTokens.AccessToken);
        HttpResponseMessage granted = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Verified in the field", expectedRowVersion = 2 });
        granted.StatusCode.ShouldBe(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Settlement_ShouldExposeNotRequired_WhenNoLineHasADifference()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId, balanceQuantity: 5m);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);

        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 5m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/complete", new { expectedRowVersion = 3 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/close", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        SettlementDto settlement = await GetSettlementAsync(countId);
        settlement.Status.ShouldBe("NotRequired");
        settlement.AdjustmentId.ShouldBeNull();
        settlement.AdjustmentStatus.ShouldBeNull();
    }

    [Fact]
    public async Task Settlement_ShouldExposePendingThenSettled_WhenVarianceExists()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId, balanceQuantity: 5m);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId,
            WellKnownDottedPermissions.DocumentCreateId, WellKnownDottedPermissions.DocumentPostId,
            WellKnownDottedPermissions.DocumentViewId);
        Authenticate(tokens.AccessToken);

        seed.CountId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(seed.CountId.Value)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(seed.CountId.Value);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(seed.CountId.Value)}/lines/{lineId}/actual",
            new { actualQuantity = 7m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(seed.CountId.Value)}/lines/{lineId}/variance-reason",
            new { reason = "Shrinkage confirmed during closing review", expectedRowVersion = 3 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(seed.CountId.Value)}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(seed.CountId.Value)}/close", new { expectedRowVersion = 5 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Closing with unsettled variances is still allowed, but the unsettled state is visible.
        SettlementDto pending = await GetSettlementAsync(seed.CountId!.Value);
        pending.Status.ShouldBe("Pending");
        pending.AdjustmentId.ShouldBeNull();
        pending.AdjustmentStatus.ShouldBeNull();

        HttpResponseMessage created = await HttpClient.PostAsync(
            $"{CountRoute(seed.CountId!.Value)}/adjustment", content: null);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using JsonDocument createdBody = await ParseAsync(created);
        Guid adjustmentId = createdBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // A DRAFT adjustment is tracked but does not settle the variance (D-IC-05).
        SettlementDto draft = await GetSettlementAsync(seed.CountId.Value);
        draft.Status.ShouldBe("Pending");
        // The adjustment's id is the warehouse_document id the FK points at.
        draft.AdjustmentId.ShouldBe(adjustmentId);
        draft.AdjustmentStatus.ShouldBe("Draft");

        // Posting it settles the variance and corrects the balance through the ledger.
        await PostAdjustmentAsync(adjustmentId, userId);

        SettlementDto settled = await GetSettlementAsync(seed.CountId.Value);
        settled.Status.ShouldBe("Settled");
        settled.AdjustmentId.ShouldBe(adjustmentId);
        settled.AdjustmentStatus.ShouldBe("Posted");

        // The count found 7 against a snapshot of 5, so the balance is corrected by +2 and
        // still equals SUM(stock_movements) for that (warehouse, material) (R8 / D5).
        (decimal balance, decimal movements) =
            await GetBalanceAndMovementsAsync(seed.WarehouseId, seed.MaterialId);
        // The seeded balance of 5 is written straight into inventory_balances by
        // the seed helper, with no backing stock_movements row. The posted
        // CountVariance adjustment therefore writes the one movement the ledger
        // can prove: the count found 7 against a snapshot of 5, so the variance
        // is +2. The balance is the ledger's recomputed sum, and it must equal it.
        movements.ShouldBe(2m);
        balance.ShouldBe(movements);
    }

    [Fact]
    public async Task Membership_ShouldCountZeroBalanceMaterials()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId, balanceQuantity: 0m);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);

        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage lines = await HttpClient.GetAsync($"{CountRoute(countId)}/lines");
        lines.StatusCode.ShouldBe(HttpStatusCode.OK, await lines.Content.ReadAsStringAsync());
        using JsonDocument body = await ParseAsync(lines);
        JsonElement line = body.RootElement.GetProperty("data").EnumerateArray()
            .Single(item => item.GetProperty("materialId").GetGuid() == seed.MaterialId);
        // A5: a material whose cached balance is 0 is countable with snapshot 0.
        line.GetProperty("snapshotQuantity").GetDecimal().ShouldBe(0m);
        line.GetProperty("actualQuantity").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Listing_ShouldRespectCallerWarehouseScope_WhenWarehouseIdOmitted()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed first = await SeedCountableWarehouseAsync(userId);
        ContractSeed second = await SeedCountableWarehouseAsync(userId);
        Guid firstCountId = await SeedPlannedCountAsync(first, userId);
        Guid secondCountId = await SeedPlannedCountAsync(second, userId);

        // A7: enterprise access - the listing covers every warehouse in count.view scope.
        await GrantEnterpriseCountViewAsync(userId);
        Authenticate(tokens.AccessToken);
        HttpResponseMessage enterpriseListing = await HttpClient.GetAsync("inventory-counts");
        enterpriseListing.StatusCode.ShouldBe(HttpStatusCode.OK, await enterpriseListing.Content.ReadAsStringAsync());
        using JsonDocument listingBody = await ParseAsync(enterpriseListing);
        var listed = listingBody.RootElement.GetProperty("data").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
        listed.ShouldContain(firstCountId);
        listed.ShouldContain(secondCountId);

        // A warehouse-scoped caller sees only the assigned warehouse's counts.
        (Guid scopedUserId, AccessTokens scopedTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(scopedUserId, first.WarehouseId, WellKnownDottedPermissions.CountViewId);
        Authenticate(scopedTokens.AccessToken);
        HttpResponseMessage scopedListing = await HttpClient.GetAsync("inventory-counts");
        scopedListing.StatusCode.ShouldBe(HttpStatusCode.OK, await scopedListing.Content.ReadAsStringAsync());
        using JsonDocument scopedBody = await ParseAsync(scopedListing);
        var scopedListed = scopedBody.RootElement.GetProperty("data").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
        scopedListed.ShouldContain(firstCountId);
        scopedListed.ShouldNotContain(secondCountId);
    }

    [Fact]
    public async Task Listing_ShouldFilterInaccessibleAndUnknownWarehouseIds_ToEmptyResults()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        Guid countId = await SeedPlannedCountAsync(seed, userId);
        ContractSeed other = await SeedCountableWarehouseAsync(userId);
        await SeedPlannedCountAsync(other, userId);

        await GrantCountPermissionsAsync(userId, seed.WarehouseId, WellKnownDottedPermissions.CountViewId);
        Authenticate(tokens.AccessToken);
        HttpResponseMessage listing = await HttpClient.GetAsync(
            $"inventory-counts?warehouseId={seed.WarehouseId}");
        listing.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument listedBody = await ParseAsync(listing);
        listedBody.RootElement.GetProperty("data")
            .EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .ShouldContain(countId);

        HttpResponseMessage outside = await HttpClient.GetAsync(
            $"inventory-counts?warehouseId={other.WarehouseId}");
        outside.StatusCode.ShouldBe(HttpStatusCode.OK, await outside.Content.ReadAsStringAsync());
        using JsonDocument outsideBody = await ParseAsync(outside);
        outsideBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
        outsideBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);

        // With a status filter too (the list query is translated by the real EF/Postgres provider).
        HttpResponseMessage filtered = await HttpClient.GetAsync(
            $"inventory-counts?warehouseId={seed.WarehouseId}&status=Planned");
        filtered.StatusCode.ShouldBe(HttpStatusCode.OK, await filtered.Content.ReadAsStringAsync());
        using JsonDocument filteredBody = await ParseAsync(filtered);
        filteredBody.RootElement.GetProperty("data")
            .EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .ShouldContain(countId);

        HttpResponseMessage missing = await HttpClient.GetAsync($"inventory-counts?warehouseId={Guid.NewGuid()}");
        missing.StatusCode.ShouldBe(HttpStatusCode.OK, await missing.Content.ReadAsStringAsync());
        using JsonDocument missingBody = await ParseAsync(missing);
        missingBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task CountResourceAuthorization_ShouldSeparateOperationPermissionFromWarehouseScope()
    {
        (Guid creatorId, _) = await RegisterAndLoginAsync();
        ContractSeed inScope = await SeedCountableWarehouseAsync(creatorId);
        ContractSeed outOfScope = await SeedCountableWarehouseAsync(creatorId);
        Guid inScopeCountId = await SeedPlannedCountAsync(inScope, creatorId);
        Guid outOfScopeCountId = await SeedPlannedCountAsync(outOfScope, creatorId);

        (Guid viewerId, AccessTokens viewerTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(viewerId, outOfScope.WarehouseId, WellKnownDottedPermissions.CountViewId);
        Authenticate(viewerTokens.AccessToken);

        HttpResponseMessage existingOutOfScope = await HttpClient.GetAsync(CountRoute(inScopeCountId));
        HttpResponseMessage unknown = await HttpClient.GetAsync(CountRoute(Guid.NewGuid()));
        existingOutOfScope.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using JsonDocument outsideErrorBody = await ParseAsync(existingOutOfScope);
        using JsonDocument unknownErrorBody = await ParseAsync(unknown);
        JsonElement outsideError = outsideErrorBody.RootElement.GetProperty("error");
        JsonElement unknownError = unknownErrorBody.RootElement.GetProperty("error");
        outsideError.GetProperty("code").GetString().ShouldBe("INVENTORY_COUNTS_NOT_FOUND");
        outsideError.GetProperty("code").GetString().ShouldBe(unknownError.GetProperty("code").GetString());
        outsideError.GetProperty("message").GetString().ShouldBe(unknownError.GetProperty("message").GetString());
        outsideError.GetProperty("details").EnumerateObject().Select(item => item.Name).Order().ToArray()
            .ShouldBe(unknownError.GetProperty("details").EnumerateObject().Select(item => item.Name).Order().ToArray());

        HttpResponseMessage filtered = await HttpClient.GetAsync($"inventory-counts?warehouseId={inScope.WarehouseId}");
        filtered.StatusCode.ShouldBe(HttpStatusCode.OK, await filtered.Content.ReadAsStringAsync());
        using JsonDocument filteredBody = await ParseAsync(filtered);
        filteredBody.RootElement.GetProperty("data").GetArrayLength().ShouldBe(0);
        filteredBody.RootElement.GetProperty("pagination").GetProperty("total_items").GetInt32().ShouldBe(0);

        (Guid noCompleteId, AccessTokens noCompleteTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(noCompleteId, outOfScope.WarehouseId, WellKnownDottedPermissions.CountViewId);
        Authenticate(noCompleteTokens.AccessToken);
        HttpResponseMessage deniedMutation = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(outOfScopeCountId)}/complete", new { expectedRowVersion = 1 });
        deniedMutation.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await deniedMutation.Content.ReadAsStringAsync());
        (await ReadCountStatusAsync(outOfScopeCountId)).ShouldBe(InventoryCountStatus.Planned);

        (Guid noViewId, AccessTokens noViewTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(noViewId, outOfScope.WarehouseId, WellKnownDottedPermissions.CountEnterId);
        Authenticate(noViewTokens.AccessToken);
        HttpResponseMessage deniedRead = await HttpClient.GetAsync(CountRoute(Guid.NewGuid()));
        deniedRead.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await deniedRead.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FreezePolicy_ShouldBeChangeableOnlyWhilePlanned()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null);

        HttpResponseMessage change = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/freeze-policy", new
            {
                freezePolicy = "HardFreeze",
                freezePolicyReason = "Quarantined pending an investigation",
                expectedRowVersion = 1
            });
        change.StatusCode.ShouldBe(HttpStatusCode.OK, await change.Content.ReadAsStringAsync());

        HttpResponseMessage details = await HttpClient.GetAsync(CountRoute(countId));
        details.StatusCode.ShouldBe(HttpStatusCode.OK, await details.Content.ReadAsStringAsync());
        using JsonDocument detailBody = await ParseAsync(details);
        JsonElement detail = detailBody.RootElement.GetProperty("data");
        detail.GetProperty("freezePolicy").GetString().ShouldBe("HardFreeze");
        // The change bumped the aggregate so the next write needs the fresh row version.
        detail.GetProperty("rowVersion").GetInt32().ShouldBe(2);

        // The persisted reason is visible on the count row - the details contract exposes the
        // frozen field list only, so the reason is asserted through the store.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryCounts.AsNoTracking()
            .Where(item => item.Id == countId)
            .Select(item => item.FreezePolicyReason)
            .SingleAsync()).ShouldBe("Quarantined pending an investigation");

        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 2 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage lateChange = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/freeze-policy", new
            {
                freezePolicy = "NoFreeze",
                freezePolicyReason = "Cannot change an in-progress count",
                expectedRowVersion = 3
            });
        lateChange.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await lateChange.Content.ReadAsStringAsync());
        (await GetErrorCodeAsync(lateChange)).ShouldBe("INVENTORY_COUNTS_FREEZE_POLICY_NOT_MUTABLE");

        HttpResponseMessage missingReason = await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/freeze-policy", new
            {
                freezePolicy = "NoFreeze",
                expectedRowVersion = 3
            });
        missingReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Abort_ShouldRequireCountAbortPermission()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);

        // The reviewer role deliberately excludes count.abort (RESOLUTION-011).
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountCompleteId, WellKnownDottedPermissions.CountCloseId);
        Authenticate(tokens.AccessToken);
        Guid countId = await SeedInProgressCountWithVarianceLineAsync(seed, userId);
        HttpResponseMessage forbidden = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/cancel",
            new { expectedRowVersion = 2, reason = "Investigation suspended" });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await forbidden.Content.ReadAsStringAsync());

        (Guid abortUserId, AccessTokens abortTokens) = await RegisterAndLoginAsync();
        await GrantCountPermissionsAsync(abortUserId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountAbortId);
        Authenticate(abortTokens.AccessToken);
        HttpResponseMessage allowed = await HttpClient.PostAsJsonAsync(
            $"{CountRoute(countId)}/cancel",
            new { expectedRowVersion = 2, reason = "Investigation suspended" });
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryCount count = await context.InventoryCounts.SingleAsync(item => item.Id == countId);
        count.Status.ShouldBe(InventoryCountStatus.Aborted);
        count.AbortReason.ShouldBe("Investigation suspended");
        count.AbortedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task Adjustment_ShouldRefuseAssetVariance_WithDedicatedError()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedAssetWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId,
            WellKnownDottedPermissions.DocumentCreateId, WellKnownDottedPermissions.DocumentPostId,
            WellKnownDottedPermissions.DocumentViewId);
        Authenticate(tokens.AccessToken);

        // An InStock asset gives the asset-tracked line its snapshot of 1.
        await CreateAndPostOpeningAsync(seed, 1m);
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null, entireWarehouse: true);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 0m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Asset went missing during stocktake", expectedRowVersion = 3 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/close", new { expectedRowVersion = 5 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage attempted = await HttpClient.PostAsync(
            $"{CountRoute(countId)}/adjustment", content: null);
        attempted.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await attempted.Content.ReadAsStringAsync());
        (await GetErrorCodeAsync(attempted)).ShouldBe("INVENTORY_COUNTS_ASSET_VARIANCE_NOT_SETTLEABLE");

        // A9: the refusal is all-or-nothing - no adjustment, no adjustment document.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AsNoTracking().AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CountVarianceAdjustment_ShouldPost_AndCorrectBalanceToTheMovementSum()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        ContractSeed seed = await SeedCountableWarehouseAsync(userId);
        await GrantCountPermissionsAsync(userId, seed.WarehouseId,
            WellKnownDottedPermissions.CountViewId, WellKnownDottedPermissions.CountPlanId,
            WellKnownDottedPermissions.CountEnterId, WellKnownDottedPermissions.CountCompleteId,
            WellKnownDottedPermissions.CountCloseId,
            WellKnownDottedPermissions.DocumentCreateId, WellKnownDottedPermissions.DocumentPostId,
            WellKnownDottedPermissions.DocumentViewId);
        Authenticate(tokens.AccessToken);

        // The ledger-backed opening gives the (warehouse, material) a +5 stock movement row.
        await CreateAndPostOpeningAsync(seed, 5m);

        // plan -> start -> actuals -> variance reason -> complete -> close.
        Guid countId = await PlanCountAsync(seed, "SoftFreeze", freezePolicyReason: null, entireWarehouse: true);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/start", new { expectedRowVersion = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid lineId = await GetLineIdAsync(countId);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/actual",
            new { actualQuantity = 3m, expectedRowVersion = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PutAsJsonAsync(
            $"{CountRoute(countId)}/lines/{lineId}/variance-reason",
            new { reason = "Two units damaged during counting", expectedRowVersion = 3 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/complete", new { expectedRowVersion = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.PostAsJsonAsync($"{CountRoute(countId)}/close", new { expectedRowVersion = 5 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // The count adjustments endpoint creates the CountVariance draft document.
        HttpResponseMessage created = await HttpClient.PostAsync(
            $"{CountRoute(countId)}/adjustment", content: null);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using JsonDocument postingBody = await ParseAsync(created);
        Guid adjustmentId = postingBody.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // The posting flow requires a signed copy and a paper reference before Draft can post.
        await SeedPostingRequirementsAsync(adjustmentId, userId);
        int rowVersion = await GetDocumentRowVersionAsync(adjustmentId);
        HttpResponseMessage posted = await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{adjustmentId}/post", new { expectedRowVersion = rowVersion });
        posted.StatusCode.ShouldBe(HttpStatusCode.OK, await posted.Content.ReadAsStringAsync());

        // The balance must equal the expected corrected value AND the stock movement ledger sum.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        decimal balance = await context.InventoryBalances.AsNoTracking()
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.Quantity).SingleAsync();
        decimal movementSum = await context.StockMovements.AsNoTracking()
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.QuantityDelta).SumAsync();
        balance.ShouldBe(3m);
        movementSum.ShouldBe(3m);
        (await context.StockMovements.AsNoTracking().SingleAsync(item => item.DocumentId == adjustmentId))
            .QuantityDelta.ShouldBe(-2m);
    }

    private static string CountRoute(Guid countId) => $"inventory-counts/{countId}";

    private async Task<Guid> GetMaterialDomainIdAsync(Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await (
            from material in context.Materials.AsNoTracking()
            join family in context.MaterialFamilies.AsNoTracking() on material.FamilyId equals family.Id
            join category in context.MaterialCategories.AsNoTracking() on family.CategoryId equals category.Id
            where material.Id == materialId
            select category.MaterialDomainId).SingleAsync();
    }

    private async Task RemoveInventoryBalanceAsync(Guid warehouseId, Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryBalance balance = await context.InventoryBalances.SingleAsync(item =>
            item.WarehouseId == warehouseId && item.MaterialId == materialId);
        context.InventoryBalances.Remove(balance);
        await context.SaveChangesAsync();
    }

    private async Task SetWarehouseCanHoldStockAsync(Guid warehouseId, bool canHoldStock)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse warehouse = await context.Warehouses.SingleAsync(item => item.Id == warehouseId);
        warehouse.UpdateDetails(warehouse.Name, warehouse.WarehouseType, canHoldStock);
        await context.SaveChangesAsync();
    }

    private async Task SetWarehouseStatusAsync(Guid warehouseId, Status status)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse warehouse = await context.Warehouses.SingleAsync(item => item.Id == warehouseId);
        warehouse.SetStatus(status);
        await context.SaveChangesAsync();
    }

    private async Task SetCountCapabilityAsync(Guid warehouseId, Guid materialDomainId, bool enabled)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseCapability capability = await context.WarehouseCapabilities.SingleAsync(item =>
            item.WarehouseId == warehouseId && item.MaterialDomainId == materialDomainId);
        WarehouseCapabilityOperation? countOperation = await context.WarehouseCapabilityOperations.SingleOrDefaultAsync(
            item => item.CapabilityId == capability.Id && item.OperationType == OperationType.Count);
        if (enabled && countOperation is null)
        {
            context.WarehouseCapabilityOperations.Add(
                WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count));
        }
        else if (!enabled && countOperation is not null)
        {
            context.WarehouseCapabilityOperations.Remove(countOperation);
        }
        await context.SaveChangesAsync();
    }

    private async Task<Guid> PlanCountAsync(
        ContractSeed seed,
        string freezePolicy,
        string? freezePolicyReason,
        bool entireWarehouse = false)
    {
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = entireWarehouse ? "EntireWarehouse" : "SelectedMaterials",
            materialIds = entireWarehouse ? Array.Empty<Guid>() : new[] { seed.MaterialId },
            freezePolicy,
            freezePolicyReason
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ParseAsync(response);
        return body.RootElement.GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

    private async Task<Guid> GetLineIdAsync(Guid countId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.InventoryCountLines.AsNoTracking()
            .Where(item => item.CountId == countId)
            .Select(item => item.Id)
            .SingleAsync();
    }

    private async Task<InventoryCountStatus> ReadCountStatusAsync(Guid countId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.InventoryCounts.AsNoTracking()
            .Where(item => item.Id == countId)
            .Select(item => item.Status)
            .SingleAsync();
    }

    private async Task<SettlementDto> GetSettlementAsync(Guid countId)
    {
        HttpResponseMessage response = await HttpClient.GetAsync(CountRoute(countId));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await ParseAsync(response);
        JsonElement settlement = body.RootElement.GetProperty("data").GetProperty("settlement");
        JsonElement adjustmentId = settlement.GetProperty("adjustmentId");
        JsonElement adjustmentStatus = settlement.GetProperty("adjustmentStatus");
        return new SettlementDto(
            settlement.GetProperty("status").GetString(),
            adjustmentId.ValueKind == JsonValueKind.String ? adjustmentId.GetGuid() : null,
            adjustmentStatus.ValueKind == JsonValueKind.String ? adjustmentStatus.GetString() : null);
    }

    private async Task<string?> GetErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = await ParseAsync(response);
        return body.RootElement.GetProperty("error").GetProperty("code").GetString();
    }

    private async Task<Guid> SeedInProgressCountWithVarianceLineAsync(ContractSeed seed, Guid creatorId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow.AddSeconds(-10);
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), seed.WarehouseId, creatorId,
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse, null,
            FreezePolicy.SoftFreeze, now).Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, seed.MaterialId, null, 4m).Value;
        line.RecordActual(6m);
        context.InventoryCounts.Add(count);
        context.InventoryCountLines.Add(line);
        await context.SaveChangesAsync();
        count.Start(now.AddSeconds(5)).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        return count.Id;
    }

    private async Task<Guid> SeedPlannedCountAsync(ContractSeed seed, Guid creatorId)
    {
        DateTime now = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), seed.WarehouseId, creatorId,
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse, null,
            FreezePolicy.SoftFreeze, now).Value;
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.InventoryCounts.Add(count);
        await context.SaveChangesAsync();
        return count.Id;
    }

    private async Task SeedPostingRequirementsAsync(Guid documentId, Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), documentId,
            AttachmentType.SignedOriginal, $"m7/e2e/{suffix}.pdf", $"{suffix}.pdf", "application/pdf",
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

    private async Task CreateAndPostOpeningAsync(ContractSeed seed, decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, DocumentType.Opening, $"OPEN-{suffix}");
        document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1)).IsSuccess.ShouldBeTrue();
        Material material = await dbContext.Materials.SingleAsync(item => item.Id == seed.MaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        Result<DocumentLine> line = DocumentLine.Create(Guid.NewGuid(), document.Id, seed.MaterialId,
            seed.AssetTracked ? DocumentLineType.Asset : DocumentLineType.Normal,
            quantity, seed.UnitId, quantity, null, null, null, OpeningType.Initial,
            provenance: provenance);
        dbContext.WarehouseDocuments.Add(document);
        dbContext.DocumentLines.Add(line.Value);
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), document.Id,
            AttachmentType.SignedOriginal, $"m7/e2e-open/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, seed.PlannerId, DateTime.UtcNow);
        dbContext.DocumentAttachments.Add(attachment);
        await dbContext.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();

        using IServiceScope postingScope = factory.Services.CreateScope();
        IDocumentPostingCoordinator coordinator = postingScope.ServiceProvider
            .GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> result = await coordinator.PostAsync(
            document.Id, document.RowVersion, seed.PlannerId, CancellationToken.None);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
    }

    private async Task PostAdjustmentAsync(Guid documentId, Guid actorId)
    {
        await SeedPostingRequirementsAsync(documentId, actorId);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(item => item.Id == documentId);
        document.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        using IServiceScope postingScope = factory.Services.CreateScope();
        IDocumentPostingCoordinator coordinator = postingScope.ServiceProvider
            .GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> result = await coordinator.PostAsync(
            document.Id, document.RowVersion, actorId, CancellationToken.None);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
    }

    private async Task<(decimal Balance, decimal Movements)> GetBalanceAndMovementsAsync(
        Guid warehouseId, Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        decimal balance = await context.InventoryBalances.AsNoTracking()
            .Where(item => item.WarehouseId == warehouseId && item.MaterialId == materialId)
            .Select(item => item.Quantity)
            .SingleAsync();
        decimal movements = await context.StockMovements.AsNoTracking()
            .Where(item => item.WarehouseId == warehouseId && item.MaterialId == materialId)
            .SumAsync(item => item.QuantityDelta);
        return (balance, movements);
    }

    private async Task GrantCountPermissionsAsync(Guid userId, Guid warehouseId, params Guid[] permissionIds)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 contract role {roleId:N}", "دور اختبار عقود الجرد", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(permissionIds.Select(permissionId => RolePermission.Create(roleId, permissionId)));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task GrantEnterpriseCountViewAsync(Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 enterprise viewer {roleId:N}", "دور اختبار قراءة الجرد", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Enterprise));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.CountViewId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Enterprise, null));
        await context.SaveChangesAsync();
    }

    private async Task<ContractSeed> SeedCountableWarehouseAsync(
        Guid creatorId,
        decimal balanceQuantity = 5m)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Contract Org {suffix}", $"CO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Contract Site {suffix}", $"CS{suffix}", null);
        var warehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Contract Warehouse {suffix}", $"CW{suffix}", "Main", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Contract Unit {suffix}", $"CU{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Contract Domain {suffix}", $"CD{suffix}");
        var category = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Contract Category {suffix}", $"CC{suffix}");
        var family = MaterialFamily.Create(Guid.NewGuid(), category.Id, $"Contract Family {suffix}", $"CF{suffix}");
        var material = Material.Create(Guid.NewGuid(), family.Id, unit.Id, $"Contract Material {suffix}", null,
            $"CM{suffix}", MaterialKind.Consumable, TrackingType.Quantity, false, null);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
        context.AddRange(organization, site, warehouse, unit, domain, category, family, material, capability,
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Opening),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Adjustment));
        var balance = InventoryBalance.CreateZero(Guid.NewGuid(), warehouse.Id, material.Id, DateTime.UtcNow);
        balance.SetQuantity(balanceQuantity, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
        context.Add(balance);
        await context.SaveChangesAsync();
        return new ContractSeed(creatorId, warehouse.Id, material.Id, unit.Id, AssetTracked: false);
    }

    private async Task<ContractSeed> SeedAssetWarehouseAsync(Guid creatorId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Asset Org {suffix}", $"AO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Asset Site {suffix}", $"AS{suffix}", null);
        var warehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Asset Warehouse {suffix}", $"AW{suffix}", "Main", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Asset Unit {suffix}", $"AU{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Asset Domain {suffix}", $"AD{suffix}");
        var category = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Asset Category {suffix}", $"AC{suffix}");
        var family = MaterialFamily.Create(Guid.NewGuid(), category.Id, $"Asset Family {suffix}", $"AF{suffix}");
        var material = Material.Create(Guid.NewGuid(), family.Id, unit.Id, $"Asset Material {suffix}", null,
            $"AM{suffix}", MaterialKind.Asset, TrackingType.Serial, false, null);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
        context.AddRange(organization, site, warehouse, unit, domain, category, family, material, capability,
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Opening),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Adjustment));
        await context.SaveChangesAsync();
        return new ContractSeed(creatorId, warehouse.Id, material.Id, unit.Id, AssetTracked: true);
    }

    private sealed record ContractSeed(
        Guid PlannerId,
        Guid WarehouseId,
        Guid MaterialId,
        Guid UnitId,
        bool AssetTracked)
    {
        public Guid? CountId { get; set; }
    }

    private sealed record SettlementDto(string? Status, Guid? AdjustmentId, string? AdjustmentStatus);
}
