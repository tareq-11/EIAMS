using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Posting;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentAttachments;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.IssueTos;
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
/// Freeze-engine and adjustment coverage.
/// <para>
/// G-5 (v1) rejects planning a count with <c>HardFreeze</c>/<c>NoFreeze</c> at the API
/// boundary (<c>PlanInventoryCountCommandValidator</c>), so the freeze tests here seed their
/// HardFreeze counts out of band through the domain aggregate
/// (<see cref="StartHardFreezeAsync"/> / <c>CreatePlannedSelectedCountAsync</c>) rather than
/// through <c>POST /inventory-counts</c>. That is deliberate: the freeze engine is unchanged and
/// must still honour a pre-existing HardFreeze row, while the endpoint-level rejection of new
/// HardFreeze planning is asserted in <c>M7.FreezePolicyV1GuardApiTests</c>.
/// </para>
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class M7AdjustmentAndFreezeTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public M7AdjustmentAndFreezeTests(IntegrationTestWebAppFactory factory)
        : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task QuantityAdjustment_Should_PostSignedDifference_AndUpdateBalance()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, -2m);

        // Act
        Result<Guid> result = await PostAsync(adjustment.Id, adjustment.RowVersion, seed.UserId);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        decimal balance = await dbContext.InventoryBalances
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.Quantity).SingleAsync();
        balance.ShouldBe(3m);
        StockMovement movement = await dbContext.StockMovements.SingleAsync(item => item.DocumentId == adjustment.Id);
        movement.MovementType.ShouldBe(MovementType.AdjustmentOut);
        movement.QuantityDelta.ShouldBe(-2m);
        (await dbContext.InventoryAdjustments.SingleAsync(item => item.Id == adjustment.Id)).Status
            .ShouldBe(InventoryAdjustmentStatus.Posted);
    }

    [Fact]
    public async Task HardFreeze_Should_BlockIntersectingPosting_WithoutPartialLedgerChanges()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, -1m);
        await StartHardFreezeAsync(seed);

        // Act
        Result<Guid> result = await PostAsync(adjustment.Id, adjustment.RowVersion, seed.UserId);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryCounts.PostingBlocked");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await dbContext.StockMovements.AnyAsync(item => item.DocumentId == adjustment.Id)).ShouldBeFalse();
        (await dbContext.WarehouseDocuments.SingleAsync(item => item.Id == adjustment.Id)).DocumentStatus
            .ShouldBe(DocumentStatus.Draft);
    }

    [Fact]
    public async Task HardFreeze_Should_AllowPosting_WhenCountMembershipDoesNotOverlap()
    {
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, 1m);
        Guid unrelatedMaterialId = await CreateSecondMaterialAsync(seed);
        (Guid countUserId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryCountPlanAsync(countUserId, seed.WarehouseId);
        Guid countId = await CreatePlannedSelectedCountAsync(seed, unrelatedMaterialId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage start = await HttpClient.PostAsJsonAsync(
            $"inventory-counts/{countId}/start", new { expectedRowVersion = 1 });
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync());

        Result<PostingOutcome> posted = await PostWithOutcomeAsync(
            adjustment.Id, adjustment.RowVersion, seed.UserId);

        posted.IsSuccess.ShouldBeTrue(posted.IsFailure ? posted.Error.ToString() : null);
        posted.Value.Warnings.ShouldBeEmpty();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.StockMovements.AnyAsync(item => item.DocumentId == adjustment.Id)).ShouldBeTrue();
        (await context.WarehouseDocuments.SingleAsync(item => item.Id == adjustment.Id)).DocumentStatus
            .ShouldBe(DocumentStatus.Posted);
    }

    [Fact]
    public async Task HardFreeze_Should_BlockMultiMaterialPostingOnAnyPartialIntersection()
    {
        M7Seed seed = await SeedAsync();
        Guid unrelatedMaterialId = await CreateSecondMaterialAsync(seed);
        SubmittedDocument adjustment = await CreateDraftMultiMaterialAdjustmentAsync(seed, unrelatedMaterialId);
        await StartHardFreezeAsync(seed);

        Result<Guid> posted = await PostAsync(adjustment.Id, adjustment.RowVersion, seed.UserId);

        posted.IsFailure.ShouldBeTrue();
        posted.Error.Code.ShouldBe("InventoryCounts.PostingBlocked");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.StockMovements.AnyAsync(item => item.DocumentId == adjustment.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task ConcurrentCountStartAndPosting_ShouldHonorExactMembershipUnderWarehouseLock()
    {
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, -1m);
        (Guid countUserId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryCountPlanAsync(countUserId, seed.WarehouseId);
        Guid countId = await CreatePlannedSelectedCountAsync(seed, seed.MaterialId);
        Authenticate(tokens.AccessToken);

        Task<HttpResponseMessage> startTask = HttpClient.PostAsJsonAsync(
            $"inventory-counts/{countId}/start", new { expectedRowVersion = 1 });
        Task<Result<PostingOutcome>> postTask = PostWithOutcomeAsync(
            adjustment.Id, adjustment.RowVersion, seed.UserId);
        await Task.WhenAll(startTask, postTask);
        using HttpResponseMessage start = await startTask;
        Result<PostingOutcome> posted = await postTask;
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        decimal finalBalance = await context.InventoryBalances
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.Quantity)
            .SingleAsync();
        decimal snapshot = await context.InventoryCountLines
            .Where(item => item.CountId == countId && item.MaterialId == seed.MaterialId)
            .Select(item => item.SnapshotQuantity)
            .SingleAsync();

        if (posted.IsSuccess)
        {
            // Posting won the warehouse lock first; Start must snapshot its committed result.
            finalBalance.ShouldBe(4m);
            snapshot.ShouldBe(finalBalance);
        }
        else
        {
            // Start won the warehouse lock first; exact membership blocks the intersecting post.
            posted.Error.Code.ShouldBe("InventoryCounts.PostingBlocked");
            finalBalance.ShouldBe(5m);
            snapshot.ShouldBe(finalBalance);
        }
    }

    [Fact]
    public async Task HardFreeze_Should_BlockReversalFromImmutableSourceMovementIntersection()
    {
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument source = await CreateDraftAdjustmentAsync(seed, 1m);
        (await PostAsync(source.Id, source.RowVersion, seed.UserId)).IsSuccess.ShouldBeTrue();
        await StartHardFreezeAsync(seed);

        (Guid reversalUserId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentCreateAsync(reversalUserId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        HttpResponseMessage createReversal = await HttpClient.PostAsJsonAsync(
            $"adjustments/{source.Id}/reverse",
            new { reason = "Freeze audit trail", rowVersion = await GetPostedRowVersionAsync(source.Id) });
        createReversal.StatusCode.ShouldBe(HttpStatusCode.Created, await createReversal.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? reversalEnvelope = await createReversal.Content
            .ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        reversalEnvelope.ShouldNotBeNull();
        await SubmitReversalAsync(seed, reversalEnvelope.Data.Id);

        int reversalRowVersion;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            reversalRowVersion = await context.WarehouseDocuments
                .Where(item => item.Id == reversalEnvelope.Data.Id)
                .Select(item => item.RowVersion)
                .SingleAsync();
        }

        Result<Guid> posted = await PostAsync(reversalEnvelope.Data.Id, reversalRowVersion, seed.UserId);

        posted.IsFailure.ShouldBeTrue();
        posted.Error.Code.ShouldBe("InventoryCounts.PostingBlocked");
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext assertContext = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await assertContext.StockMovements.AnyAsync(item => item.DocumentId == reversalEnvelope.Data.Id))
            .ShouldBeFalse();
        (await assertContext.WarehouseDocuments.SingleAsync(item => item.Id == source.Id)).DocumentStatus
            .ShouldBe(DocumentStatus.Posted);
        (await assertContext.InventoryBalances.Where(item => item.WarehouseId == seed.WarehouseId &&
            item.MaterialId == seed.MaterialId).Select(item => item.Quantity).SingleAsync()).ShouldBe(6m);
    }

    [Fact]
    public async Task NoFreeze_Should_NotBlockPosting()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, 1m);
        await StartCountAsync(seed, FreezePolicy.NoFreeze);

        // Act
        Result<PostingOutcome> result = await PostWithOutcomeAsync(
            adjustment.Id,
            adjustment.RowVersion,
            seed.UserId);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task SoftFreeze_Should_PostAndReturnObservableWarning()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, 1m);
        await StartCountAsync(seed, FreezePolicy.SoftFreeze);

        // Act
        Result<PostingOutcome> result = await PostWithOutcomeAsync(
            adjustment.Id,
            adjustment.RowVersion,
            seed.UserId);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        PostingWarning warning = result.Value.Warnings.ShouldHaveSingleItem();
        warning.Code.ShouldBe("InventoryCounts.SoftFreezeActive");
        warning.WarehouseId.ShouldBe(seed.WarehouseId);
    }

    [Fact]
    public async Task FreezeStatus_Should_ReturnSoftFreezeThroughHttpEnvelope()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await StartCountAsync(seed, FreezePolicy.SoftFreeze);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryCountViewAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/inventory-freeze-status");

        // Assert
        response.EnsureSuccessStatusCode();
        ApiEnvelope<FreezeStatusDto>? envelope =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<FreezeStatusDto>>();
        envelope.ShouldNotBeNull();
        envelope.Success.ShouldBeTrue();
        envelope.Data.IsPostingBlocked.ShouldBeFalse();
        envelope.Data.IsProvisional.ShouldBeTrue();
        envelope.Data.HasSoftFreezeWarning.ShouldBeTrue();
        envelope.Data.ActiveCounts.ShouldHaveSingleItem().FreezePolicy.ShouldBe("SoftFreeze");
    }

    [Fact]
    public async Task FreezeStatus_Should_ExposeHardFreezeAsPostingBlocked()
    {
        M7Seed seed = await SeedAsync();
        await StartHardFreezeAsync(seed);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryCountViewAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/inventory-freeze-status");

        response.EnsureSuccessStatusCode();
        ApiEnvelope<FreezeStatusDto>? envelope =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<FreezeStatusDto>>();
        envelope.ShouldNotBeNull();
        envelope.Success.ShouldBeTrue();
        // A8: an in-progress HardFreeze count blocks posting for the whole warehouse.
        envelope.Data.IsPostingBlocked.ShouldBeTrue();
        envelope.Data.IsProvisional.ShouldBeTrue();
        envelope.Data.HasSoftFreezeWarning.ShouldBeFalse();
        envelope.Data.ActiveCounts.ShouldHaveSingleItem().FreezePolicy.ShouldBe("HardFreeze");
    }

    [Fact]
    public async Task PostDocument_Should_ReturnSoftFreezeWarningThroughHttpEnvelope()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument adjustment = await CreateDraftAdjustmentAsync(seed, 1m);
        await StartCountAsync(seed, FreezePolicy.SoftFreeze);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantInventoryCountViewAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{adjustment.Id}/post",
            new { expectedRowVersion = adjustment.RowVersion });

        // Assert
        response.EnsureSuccessStatusCode();
        ApiEnvelope<PostDocumentDto>? envelope =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<PostDocumentDto>>();
        envelope.ShouldNotBeNull();
        envelope.Success.ShouldBeTrue();
        envelope.Data.DocumentId.ShouldBe(adjustment.Id);
        PostingWarningDto warning = envelope.Data.Warnings.ShouldHaveSingleItem();
        warning.Code.ShouldBe("InventoryCounts.SoftFreezeActive");
        warning.WarehouseId.ShouldBe(seed.WarehouseId);
    }

    [Fact]
    public async Task OpeningRegisteredAsset_Should_DeriveInStockFromCurrentStatusView()
    {
        // Arrange: an asset-tracked material registered by an Opening Balance (D-OPEN-02).
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);

        // Act: read the asset's derived status straight from the v_asset_current_status view.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await context.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        AssetCurrentStatusView status = await context.AssetCurrentStatuses.AsNoTracking()
            .SingleAsync(item => item.AssetId == asset.Id);

        // Assert: OpeningRegistered must map to InStock, never Unknown, so the disposal picker and
        // disposal posting both accept the asset. This guards the view from drifting from the enum.
        status.LatestMovementType.ShouldBe(AssetMovementType.OpeningRegistered);
        status.CurrentStatus.ShouldBe(AssetCurrentStatus.InStock);
    }

    [Fact]
    public async Task OpeningRegisteredAsset_Should_BeIssuableAndDeriveIssuedStatus()
    {
        // Arrange: an asset-tracked material registered by an Opening Balance derives InStock,
        // so the Issue posting re-validation must accept it.
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);

        // Act: issuing the freshly opened asset must succeed (guards AssetNotInStock regression).
        await CreateAndPostAssetIssueAsync(seed, asset.Id);

        // Assert: the issue records custody, and the view now derives Issued.
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        AssetCurrentStatusView status = await context.AssetCurrentStatuses.AsNoTracking()
            .SingleAsync(item => item.AssetId == asset.Id);
        status.CurrentStatus.ShouldBe(AssetCurrentStatus.Issued);
        (await context.Custodies.AnyAsync(item =>
            item.AssetId == asset.Id && item.Status == CustodyStatus.Active)).ShouldBeTrue();
    }

    [Fact]
    public async Task InStockAssetDisposal_Should_DecrementBalanceAndBecomeTerminal()
    {
        // Arrange
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        SubmittedDocument disposal = await CreateDraftDisposalAsync(seed, asset.Id);

        // Act
        Result<Guid> result = await PostAsync(disposal.Id, disposal.RowVersion, seed.UserId);

        // Assert
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        AssetMovementHistory latest = await dbContext.AssetMovementHistories
            .Where(item => item.AssetId == asset.Id)
            .OrderByDescending(item => item.MovedAtUtc).ThenByDescending(item => item.Id)
            .FirstAsync();
        latest.MovementType.ShouldBe(AssetMovementType.Disposed);
        decimal balance = await dbContext.InventoryBalances
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.Quantity).SingleAsync();
        balance.ShouldBe(0m);
    }

    [Fact]
    public async Task CustodiedAssetDisposal_Should_CloseCustodyWithoutSecondStockDecrement()
    {
        // Arrange
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        await CreateAndPostAssetIssueAsync(seed, asset.Id);
        SubmittedDocument disposal = await CreateDraftDisposalAsync(seed, asset.Id, -0m);

        // Act
        Result<Guid> result = await PostAsync(disposal.Id, disposal.RowVersion, seed.UserId);

        // Assert
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Custody custody = await dbContext.Custodies.SingleAsync(item => item.AssetId == asset.Id);
        custody.Status.ShouldBe(CustodyStatus.Closed);
        custody.DisposalDocumentId.ShouldBe(disposal.Id);
        (await dbContext.StockMovements.AnyAsync(item => item.DocumentId == disposal.Id)).ShouldBeFalse();
        decimal balance = await dbContext.InventoryBalances
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.MaterialId)
            .Select(item => item.Quantity).SingleAsync();
        balance.ShouldBe(0m);
    }

    [Fact]
    public async Task ConcurrentDisposals_Should_AllowExactlyOneWinnerForSameAsset()
    {
        // Arrange
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        SubmittedDocument first = await CreateDraftDisposalAsync(seed, asset.Id);
        SubmittedDocument second = await CreateDraftDisposalAsync(seed, asset.Id);

        // Act
        Result<Guid>[] results = await Task.WhenAll(
            PostAsync(first.Id, first.RowVersion, seed.UserId),
            PostAsync(second.Id, second.RowVersion, seed.UserId));

        // Assert
        results.Count(result => result.IsSuccess).ShouldBe(1,
            string.Join(", ", results.Select(result => result.IsFailure ? result.Error.Code : "POSTED")));
        Result<Guid> loser = results.Single(result => result.IsFailure);
        loser.Error.Code.ShouldBe("Disposals.AssetAlreadyDisposed");
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.AssetMovementHistories.CountAsync(item =>
            item.AssetId == asset.Id && item.MovementType == AssetMovementType.Disposed)).ShouldBe(1);
    }

    [Fact]
    public async Task CreateReversal_Should_ReturnExactConflict_ForPostedDisposal()
    {
        // Arrange
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        SubmittedDocument disposal = await CreateDraftDisposalAsync(seed, asset.Id);
        Result<Guid> disposalPost = await PostAsync(disposal.Id, disposal.RowVersion, seed.UserId);
        disposalPost.IsSuccess.ShouldBeTrue(disposalPost.IsFailure ? disposalPost.Error.ToString() : null);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentCreateAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            $"adjustments/{disposal.Id}/reverse",
            new { reason = "Incorrect disposal", rowVersion = await GetPostedRowVersionAsync(disposal.Id) });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ApiErrorEnvelope? envelope = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        envelope.ShouldNotBeNull();
        envelope.Success.ShouldBeFalse();
        envelope.Error.Code.ShouldBe("DISPOSALS_REVERSAL_NOT_ALLOWED");
    }

    [Fact]
    public async Task PostedDisposalPolicy_Should_NotOfferReverse()
    {
        // Arrange (D-ADJ-01: a disposal is terminal, so the policy must not advertise Reverse)
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        SubmittedDocument disposal = await CreateDraftDisposalAsync(seed, asset.Id);
        (await PostAsync(disposal.Id, disposal.RowVersion, seed.UserId))
            .IsSuccess.ShouldBeTrue();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantAdjustmentApiPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync($"warehouse-documents/{disposal.Id}/policy");
        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        ApiEnvelope<WarehouseDocumentPolicyDto>? envelope =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<WarehouseDocumentPolicyDto>>();
        envelope.ShouldNotBeNull();
        DocumentActionDto? reverse = envelope.Data.Actions.SingleOrDefault(item => item.Action == "Reverse");
        reverse.ShouldNotBeNull();
        reverse.Allowed.ShouldBeFalse();
        reverse.Presentation.ShouldBe("Disabled");
        reverse.ReasonCode.ShouldBe("Disposals.ReversalNotAllowed");
    }

    [Fact]
    public async Task PostedAdjustmentReversal_Should_BeRetrievableThroughAdjustmentApi()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        await CreateAndPostOpeningAsync(seed, 5m);
        SubmittedDocument source = await CreateDraftAdjustmentAsync(seed, 3m);
        (await PostAsync(source.Id, source.RowVersion, seed.UserId))
            .IsSuccess.ShouldBeTrue();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantAdjustmentApiPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage createReversal = await HttpClient.PostAsJsonAsync(
            $"adjustments/{source.Id}/reverse",
            new { reason = "Wrong variance", rowVersion = await GetPostedRowVersionAsync(source.Id) });
        createReversal.StatusCode.ShouldBe(HttpStatusCode.Created, await createReversal.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? reversalEnvelope = await createReversal.Content
            .ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        reversalEnvelope.ShouldNotBeNull();
        Guid reversalId = reversalEnvelope.Data.Id;

        await SubmitReversalAsync(seed, reversalId);
        int reversalRowVersion = await GetPostedRowVersionAsync(reversalId);
        (await PostAsync(reversalId, reversalRowVersion, seed.UserId))
            .IsSuccess.ShouldBeTrue();

        // Act
        HttpResponseMessage byId = await HttpClient.GetAsync($"adjustments/{reversalId}");
        HttpResponseMessage list = await HttpClient.GetAsync("adjustments");

        // Assert
        byId.StatusCode.ShouldBe(HttpStatusCode.OK, await byId.Content.ReadAsStringAsync());
        ApiEnvelope<AdjustmentDetailsDto>? detail = await byId.Content.ReadFromJsonAsync<ApiEnvelope<AdjustmentDetailsDto>>();
        detail.ShouldNotBeNull();
        detail.Data.Id.ShouldBe(reversalId);
        detail.Data.Status.ShouldBe("Posted");
        detail.Data.DocumentStatus.ShouldBe("Posted");
        detail.Data.CountId.ShouldBeNull();
        detail.Data.Lines.ShouldHaveSingleItem();
        detail.Data.Lines[0].Difference.ShouldBe(-3m);

        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        ApiEnvelope<IReadOnlyList<AdjustmentListItemDto>>? listEnvelope =
            await list.Content.ReadFromJsonAsync<ApiEnvelope<IReadOnlyList<AdjustmentListItemDto>>>();
        listEnvelope.ShouldNotBeNull();
        AdjustmentListItemDto listed = listEnvelope.Data.Single(item => item.Id == reversalId);
        listed.Status.ShouldBe("Posted");
        listed.LineCount.ShouldBe(1);
        listed.TotalDifference.ShouldBe(-3m);

        // A reversal is terminal for this aggregate too: reversing the reversal keeps failing with
        // the established NotEligibleForReversal problem contract (CreateReversalDocumentCommandHandler).
        HttpResponseMessage reReverse = await HttpClient.PostAsJsonAsync(
            $"adjustments/{reversalId}/reverse",
            new { reason = "again", rowVersion = detail.Data.RowVersion });
        reReverse.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await reReverse.Content.ReadAsStringAsync());
        ApiErrorEnvelope? reReverseEnvelope = await reReverse.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        reReverseEnvelope.ShouldNotBeNull();
        reReverseEnvelope.Error.Code.ShouldBe("WAREHOUSE_DOCUMENTS_NOT_ELIGIBLE_FOR_REVERSAL");
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_ReturnConflict_WhenCountAlreadyClaimed()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage first = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "First adjustment",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Shelf damage" } },
            rowVersion = 1
        });
        first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync());

        // Act
        HttpResponseMessage second = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Duplicate adjustment",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });

        // Assert (one adjustment per count is the rule; the violation must not leak as a 500)
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict, await second.Content.ReadAsStringAsync());
        ApiErrorEnvelope? envelope = await second.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        envelope.ShouldNotBeNull();
        envelope.Error.Code.ShouldBe("INVENTORY_ADJUSTMENTS_ALREADY_EXISTS_FOR_COUNT");
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_RejectMismatchedReason_AtCreation_WithoutDraftRow()
    {
        // Arrange: the count carries variance +1 with reason "Shelf damage"; the draft line's
        // reason differs. Lines freeze once countId is set, so this must never reach posting.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        string wrongReason = $"wrong-{Guid.NewGuid():N}";

        // Act
        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = wrongReason } },
            rowVersion = 1
        });

        // Assert
        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        string body = await create.Content.ReadAsStringAsync();
        using var bodyDocument = JsonDocument.Parse(body);
        JsonElement errorElement = bodyDocument.RootElement.GetProperty("error");
        errorElement.GetProperty("code").GetString().ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_MISMATCH");
        JsonElement details = errorElement.GetProperty("details");
        JsonElement mismatchedReasonLines = details.GetProperty("mismatched_lines");
        mismatchedReasonLines.GetArrayLength().ShouldBe(1);
        mismatchedReasonLines[0].GetProperty("material_id").GetGuid().ShouldBe(seed.MaterialId);
        mismatchedReasonLines[0].GetProperty("expected_difference").GetDecimal().ShouldBe(1m);
        mismatchedReasonLines[0].GetProperty("expected_reason").GetString().ShouldBe("Shelf damage");
        mismatchedReasonLines[0].GetProperty("actual_difference").GetDecimal().ShouldBe(1m);
        mismatchedReasonLines[0].GetProperty("actual_reason").GetString().ShouldBe(wrongReason);
        details.GetProperty("missing_material_ids").GetArrayLength().ShouldBe(0);
        details.GetProperty("extra_material_ids").GetArrayLength().ShouldBe(0);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
        (await context.AdjustmentLines.AnyAsync(item => item.Reason == wrongReason)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_RejectEmptyLines_WithMissingCountVarianceMaterials()
    {
        // Arrange: lines freeze once countId is set (CountLinkedImmutable), so a zero-line
        // CountVariance draft can never gain the count's variance lines — it must be rejected
        // at creation, with the count's variance materials named as missing.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        string body = await create.Content.ReadAsStringAsync();
        using var bodyDocument = JsonDocument.Parse(body);
        JsonElement errorElement = bodyDocument.RootElement.GetProperty("error");
        errorElement.GetProperty("code").GetString().ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_MISMATCH");
        JsonElement details = errorElement.GetProperty("details");
        details.GetProperty("count_id").GetGuid().ShouldBe(countId);
        var missingMaterialIds = details.GetProperty("missing_material_ids")
            .EnumerateArray().Select(item => item.GetGuid()).ToList();
        missingMaterialIds.ShouldBe(new[] { seed.MaterialId });
        details.GetProperty("extra_material_ids").GetArrayLength().ShouldBe(0);
        details.GetProperty("mismatched_lines").GetArrayLength().ShouldBe(0);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_RejectEmptyLines_WhenCountHasNoVarianceLines()
    {
        // Arrange: a count with no variance lines would satisfy the variance predicate (0 == 0),
        // but a zero-line draft can still never gain lines or be posted, so it is refused with
        // the dedicated empty-draft error instead of being accepted as a dead-end document.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountWithoutVarianceAsync(seed);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        ApiErrorEnvelope? envelope = await create.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        envelope.ShouldNotBeNull();
        envelope.Error.Code.ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_LINES_REQUIRED");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateDirectCorrectionAdjustment_Should_AcceptEmptyLines_WithoutCountVarianceCheck()
    {
        // Arrange: the empty-draft path is legitimate for DirectCorrection — it has no count and
        // lines are added one by one afterwards, so the creation-time variance rule must not fire.
        M7Seed seed = await SeedAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Damaged in storage",
            lines = Array.Empty<object>(),
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? created = await create.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        created.ShouldNotBeNull();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryAdjustment adjustment = await context.InventoryAdjustments.SingleAsync(
            item => item.Id == created.Data.Id);
        adjustment.CountId.ShouldBeNull();
        adjustment.AdjustmentKind.ShouldBe(AdjustmentKind.DirectCorrection);
        (await context.AdjustmentLines.AnyAsync(item => item.AdjustmentId == adjustment.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_ReportExtraLineMaterial_AndNotTheCountMaterials()
    {
        // Arrange: the draft line for the count's material is CORRECT, plus one line for a
        // material the count has no variance for. Every count line still matches, so the
        // diagnosis must blame the extra material â€” not stay silent, and not call the count's
        // own material "missing".
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid extraMaterialId = await CreateSecondMaterialAsync(seed);
        Guid unrelatedMaterialId = await CreateSecondMaterialAsync(seed);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[]
            {
                new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Shelf damage" },
                new { materialId = extraMaterialId, quantityDelta = 1m, reason = "Walk-in stock" }
            },
            rowVersion = 1
        });

        // Assert: the whole draft is rejected, one adjustment per count still holds.
        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        string body = await create.Content.ReadAsStringAsync();
        using var bodyDocument = JsonDocument.Parse(body);
        JsonElement errorElement = bodyDocument.RootElement.GetProperty("error");
        errorElement.GetProperty("code").GetString().ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_MISMATCH");
        JsonElement extraDetails = errorElement.GetProperty("details");
        extraDetails.GetProperty("count_id").GetGuid().ShouldBe(countId);
        var missingMaterialIds = extraDetails.GetProperty("missing_material_ids")
            .EnumerateArray().Select(item => item.GetGuid()).ToList();
        missingMaterialIds.ShouldBe(Array.Empty<Guid>());
        var extraMaterialIds = extraDetails.GetProperty("extra_material_ids")
            .EnumerateArray().Select(item => item.GetGuid()).ToList();
        extraMaterialIds.ShouldBe(new[] { extraMaterialId });
        extraMaterialIds.ShouldNotContain(seed.MaterialId);
        extraMaterialIds.ShouldNotContain(unrelatedMaterialId);
        extraDetails.GetProperty("mismatched_lines").GetArrayLength().ShouldBe(0);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_ReportMissingCountVarianceMaterial()
    {
        // Arrange: the count carries variance for two materials; the draft reproduces only one.
        M7Seed seed = await SeedAsync();
        Guid otherCountMaterialId = await CreateSecondMaterialAsync(seed);
        Guid countId = await SeedClosedCountAsync(
            seed, varianceReason: "Shelf damage", extraVarianceMaterialId: otherCountMaterialId);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Shelf damage" } },
            rowVersion = 1
        });

        // Assert
        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        string body = await create.Content.ReadAsStringAsync();
        using var bodyDocument = JsonDocument.Parse(body);
        JsonElement errorElement = bodyDocument.RootElement.GetProperty("error");
        errorElement.GetProperty("code").GetString().ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_MISMATCH");
        JsonElement details = errorElement.GetProperty("details");
        var missingMaterialIds = details.GetProperty("missing_material_ids")
            .EnumerateArray().Select(item => item.GetGuid()).ToList();
        missingMaterialIds.ShouldBe(new[] { otherCountMaterialId });
        details.GetProperty("extra_material_ids").GetArrayLength().ShouldBe(0);
        details.GetProperty("mismatched_lines").GetArrayLength().ShouldBe(0);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_ReportMismatchedDifference_OnceWithExpectedValues()
    {
        // Arrange: same material on both sides, correct reason, wrong difference â€” classified
        // exactly once as mismatched, never also as missing or extra.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 2m, reason = "Shelf damage" } },
            rowVersion = 1
        });

        // Assert
        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        string body = await create.Content.ReadAsStringAsync();
        using var bodyDocument = JsonDocument.Parse(body);
        JsonElement errorElement = bodyDocument.RootElement.GetProperty("error");
        errorElement.GetProperty("code").GetString().ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_VARIANCE_MISMATCH");
        JsonElement details = errorElement.GetProperty("details");
        JsonElement mismatchedLines = details.GetProperty("mismatched_lines");
        mismatchedLines.GetArrayLength().ShouldBe(1);
        mismatchedLines[0].GetProperty("material_id").GetGuid().ShouldBe(seed.MaterialId);
        mismatchedLines[0].GetProperty("expected_difference").GetDecimal().ShouldBe(1m);
        mismatchedLines[0].GetProperty("expected_reason").GetString().ShouldBe("Shelf damage");
        mismatchedLines[0].GetProperty("actual_difference").GetDecimal().ShouldBe(2m);
        mismatchedLines[0].GetProperty("actual_reason").GetString().ShouldBe("Shelf damage");
        details.GetProperty("missing_material_ids").GetArrayLength().ShouldBe(0);
        details.GetProperty("extra_material_ids").GetArrayLength().ShouldBe(0);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_AcceptExactlyMatchingLines_AndStillPost()
    {
        // Arrange: same material, same difference (+1) and the reason copied character for
        // character from the count line's variance reason â€” the posting-time mirror must not fire.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedClosedCountAsync(seed, varianceReason: "Shelf damage");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Shelf damage" } },
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? created = await create.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        created.ShouldNotBeNull();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryAdjustment adjustment = await context.InventoryAdjustments.SingleAsync(
            item => item.CountId == countId);
        adjustment.AdjustmentKind.ShouldBe(AdjustmentKind.CountVariance);
        (await context.AdjustmentLines.SingleAsync(item => item.AdjustmentId == adjustment.Id)).Difference
            .ShouldBe(1m);

        // The created draft must still post (happy path unbroken): seed the signed copy the
        // posting flow requires, then post through the coordinator.
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), adjustment.Id,
            AttachmentType.SignedOriginal, $"m7/cv/{suffix}.pdf", $"{suffix}.pdf", "application/pdf",
            1, suffix, seed.UserId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        WarehouseDocument document = await context.WarehouseDocuments.SingleAsync(item => item.Id == adjustment.Id);
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        int rowVersion = document.RowVersion;

        Result<Guid> posted = await PostAsync(adjustment.Id, rowVersion, seed.UserId);

        posted.IsSuccess.ShouldBeTrue(posted.IsFailure ? posted.Error.ToString() : null);
        (await context.InventoryAdjustments.AsNoTracking().SingleAsync(item => item.Id == adjustment.Id)).Status
            .ShouldBe(InventoryAdjustmentStatus.Posted);
    }

    [Fact]
    public async Task CreateCountVarianceAdjustment_Should_RejectUnclosedCount_AtCreation_WithoutDraftRow()
    {
        // Arrange: mirror of the posting-time rule â€” a count that is not Closed cannot back a
        // CountVariance adjustment, so creation must refuse it too.
        M7Seed seed = await SeedAsync();
        Guid countId = await SeedOpenCountWithVarianceAsync(seed);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "CountVariance",
            countId,
            reason = "Count variance",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Shelf damage" } },
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.Conflict, await create.Content.ReadAsStringAsync());
        ApiErrorEnvelope? envelope = await create.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        envelope.ShouldNotBeNull();
        envelope.Error.Code.ShouldBe("INVENTORY_ADJUSTMENTS_COUNT_SOURCE_DRIFTED");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryAdjustments.AnyAsync(item => item.CountId == countId)).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateDirectCorrectionAdjustment_Should_BypassCountVarianceMatchRule()
    {
        // Arrange: DirectCorrection carries no count, so the new creation-time check must not apply.
        M7Seed seed = await SeedAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Damaged in storage",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = -2m, reason = "Damaged" } },
            rowVersion = 1
        });

        create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? created = await create.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        created.ShouldNotBeNull();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryAdjustment adjustment = await context.InventoryAdjustments.SingleAsync(
            item => item.Id == created.Data.Id);
        adjustment.CountId.ShouldBeNull();
        adjustment.AdjustmentKind.ShouldBe(AdjustmentKind.DirectCorrection);
    }

    [Fact]
    public async Task DirectAdjustment_ShouldRejectCapabilityRevokedAfterPickerSelectionWithoutPersisting()
    {
        M7Seed seed = await SeedAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        await using (AsyncServiceScope permissionScope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext permissionContext = permissionScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Guid roleId = await permissionContext.UserRoleScopes.Where(item => item.UserId == userId)
                .Select(item => item.RoleId).SingleAsync();
            permissionContext.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.CatalogViewId));
            await permissionContext.SaveChangesAsync();
        }
        Authenticate(tokens.AccessToken);

        HttpResponseMessage picker = await HttpClient.GetAsync(
            $"warehouse-documents/creation-materials?warehouseId={seed.WarehouseId}&documentType=Adjustment&creationFlow=Adjustment&page=1&pageSize=20");
        picker.StatusCode.ShouldBe(HttpStatusCode.OK, await picker.Content.ReadAsStringAsync());
        using JsonDocument pickerBody = await JsonDocument.ParseAsync(await picker.Content.ReadAsStreamAsync());
        pickerBody.RootElement.GetProperty("data").EnumerateArray()
            .Any(item => item.GetProperty("id").GetGuid() == seed.MaterialId).ShouldBeTrue();

        Guid capabilityId;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            capabilityId = await context.WarehouseCapabilities.Where(item => item.WarehouseId == seed.WarehouseId)
                .Select(item => item.Id).SingleAsync();
        }
        await AuthenticateAsAdministratorAsync();
        using HttpResponseMessage revoked = await HttpClient.DeleteAsync($"warehouse-capabilities/{capabilityId}");
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync());

        Authenticate(tokens.AccessToken);
        HttpResponseMessage create = await HttpClient.PostAsJsonAsync("adjustments", new
        {
            warehouseId = seed.WarehouseId,
            purpose = "DirectCorrection",
            reason = "Capability revoked after selection",
            lines = new[] { new { materialId = seed.MaterialId, quantityDelta = 1m, reason = "Surplus" } },
            rowVersion = 1
        });
        create.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await create.Content.ReadAsStringAsync());
        ApiErrorEnvelope? error = await create.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        error.ShouldNotBeNull();
        error.Error.Code.ShouldBe("WAREHOUSE_CAPABILITIES_NOT_GRANTED");

        await using AsyncServiceScope verify = factory.Services.CreateAsyncScope();
        ApplicationDbContext verifyContext = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyContext.WarehouseDocuments.CountAsync(item => item.WarehouseId == seed.WarehouseId &&
            item.DocumentType == DocumentType.Adjustment)).ShouldBe(0);
        (await verifyContext.DocumentLines.CountAsync(item => item.MaterialId == seed.MaterialId)).ShouldBe(0);
        (await verifyContext.InventoryAdjustments.CountAsync(item => item.Id ==
            verifyContext.WarehouseDocuments.Where(document => document.WarehouseId == seed.WarehouseId &&
                document.DocumentType == DocumentType.Adjustment).Select(document => document.Id).FirstOrDefault())).ShouldBe(0);
        (await verifyContext.AdjustmentLines.CountAsync(item => item.AdjustmentId ==
            verifyContext.WarehouseDocuments.Where(document => document.WarehouseId == seed.WarehouseId &&
                document.DocumentType == DocumentType.Adjustment).Select(document => document.Id).FirstOrDefault())).ShouldBe(0);
    }

    [Fact]
    public async Task CreateDisposal_Should_CreateBatchThroughHttp()
    {
        // Arrange
        M7Seed seed = await SeedAsync(assetTracked: true);
        await CreateAndPostOpeningAsync(seed, 1m);
        await using AsyncServiceScope setupScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext setupContext = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Asset asset = await setupContext.Assets.SingleAsync(item => item.MaterialId == seed.MaterialId);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            "adjustments/disposals",
            new { warehouseId = seed.WarehouseId, assetIds = new[] { asset.Id }, reason = "Damaged" });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? envelope =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        envelope.ShouldNotBeNull();
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryAdjustment adjustment = await context.InventoryAdjustments.SingleAsync(
            item => item.Id == envelope.Data.Id);
        adjustment.AdjustmentKind.ShouldBe(AdjustmentKind.Disposal);
        (await context.DocumentLines.CountAsync(item => item.DocumentId == adjustment.Id)).ShouldBe(1);
        (await context.DocumentLineAssetSelections.CountAsync(item => item.DocumentId == adjustment.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task AdjustmentLineMutations_Should_RemainAtomicThroughHttp()
    {
        // Arrange
        M7Seed seed = await SeedAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantWarehouseDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        HttpResponseMessage createResponse = await HttpClient.PostAsJsonAsync(
            "adjustments",
            new
            {
                warehouseId = seed.WarehouseId,
                purpose = "DirectCorrection",
                reason = "Variance",
                lines = Array.Empty<object>(),
                rowVersion = 1
            });
        createResponse.StatusCode.ShouldBe(
            HttpStatusCode.Created,
            await createResponse.Content.ReadAsStringAsync());
        ApiEnvelope<ResourceIdDto>? created =
            await createResponse.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        created.ShouldNotBeNull();
        Guid documentId = created.Data.Id;

        // Act
        HttpResponseMessage addResponse = await HttpClient.PostAsJsonAsync(
            $"adjustments/{documentId}/lines",
            new
            {
                materialId = seed.MaterialId,
                difference = -2m,
                unitId = seed.UnitId,
                reason = "Shortage",
                expectedRowVersion = 1
            });
        addResponse.EnsureSuccessStatusCode();
        ApiEnvelope<ResourceIdDto>? added =
            await addResponse.Content.ReadFromJsonAsync<ApiEnvelope<ResourceIdDto>>();
        added.ShouldNotBeNull();
        HttpResponseMessage updateResponse = await HttpClient.PutAsJsonAsync(
            $"adjustments/{documentId}/lines/{added.Data.Id}",
            new { difference = 3m, unitId = seed.UnitId, reason = "Surplus", expectedRowVersion = 2 });
        updateResponse.EnsureSuccessStatusCode();
        HttpResponseMessage removeResponse = await HttpClient.DeleteAsync(
            $"adjustments/{documentId}/lines/{added.Data.Id}?expectedRowVersion=3");

        // Assert
        removeResponse.EnsureSuccessStatusCode();
        await using AsyncServiceScope assertScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = assertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.DocumentLines.AnyAsync(item => item.Id == added.Data.Id)).ShouldBeFalse();
        (await context.AdjustmentLines.AnyAsync(item => item.Id == added.Data.Id)).ShouldBeFalse();
    }

    private async Task<M7Seed> SeedAsync(bool assetTracked = false)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var userId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();

        dbContext.Users.Add(User.Create(userId, $"m7-{suffix}@example.com", "M7", "Tester", "hash"));
        dbContext.Organizations.Add(Organization.Create(organizationId, $"Org {suffix}", $"O{suffix}"));
        dbContext.Sites.Add(Site.Create(siteId, organizationId, $"Site {suffix}", $"S{suffix}", null));
        dbContext.Warehouses.Add(Warehouse.Create(warehouseId, siteId, $"Warehouse {suffix}", $"W{suffix}", "Main", true));
        dbContext.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, $"Piece {suffix}", $"P{suffix}", "Count"));
        dbContext.MaterialDomains.Add(MaterialDomain.Create(domainId, $"Domain {suffix}", $"D{suffix}"));
        dbContext.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, $"Category {suffix}", $"C{suffix}"));
        dbContext.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, $"Family {suffix}", $"F{suffix}"));
        dbContext.Materials.Add(Material.Create(materialId, familyId, unitId, $"Material {suffix}", null,
            $"M{suffix}", assetTracked ? MaterialKind.Asset : MaterialKind.Consumable,
            assetTracked ? TrackingType.Serial : TrackingType.Quantity, false, null));
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouseId, domainId);
        dbContext.WarehouseCapabilities.Add(capability);
        dbContext.WarehouseCapabilityOperations.AddRange(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Receiving),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Issue),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Adjustment),
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count),
            // Opening documents additionally require the dedicated Opening operation (D-OPEN-02).
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Opening));
        await dbContext.SaveChangesAsync();
        return new M7Seed(userId, siteId, warehouseId, unitId, materialId, assetTracked);
    }

    private async Task CreateAndPostOpeningAsync(M7Seed seed, decimal quantity)
    {
        SubmittedDocument document = await CreateSubmittedDocumentAsync(
            seed, DocumentType.Opening, quantity, OpeningType.Initial, null);
        Result<Guid> result = await PostAsync(document.Id, document.RowVersion, seed.UserId);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
    }

    private async Task<SubmittedDocument> CreateDraftAdjustmentAsync(M7Seed seed, decimal difference)
    {
        return await CreateSubmittedDocumentAsync(seed, DocumentType.Adjustment,
            Math.Abs(difference), null, difference);
    }

    private async Task<SubmittedDocument> CreateSubmittedDocumentAsync(
        M7Seed seed,
        DocumentType type,
        decimal quantity,
        OpeningType? openingType,
        decimal? difference)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), seed.WarehouseId, type, $"{type}-{suffix}");
        if (type == DocumentType.Opening)
        {
            // Opening documents must carry their cut-off date before leaving Draft
            // (CHECK: document_type <> 'Opening' OR opening_as_of_date IS NOT NULL).
            document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1)).IsSuccess.ShouldBeTrue();
        }
        Material material = await dbContext.Materials.SingleAsync(item => item.Id == seed.MaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        Result<DocumentLine> line = DocumentLine.Create(Guid.NewGuid(), document.Id, seed.MaterialId,
            seed.AssetTracked ? DocumentLineType.Asset : DocumentLineType.Normal,
            quantity, seed.UnitId, quantity, null, null, null, openingType, provenance: provenance);
        dbContext.WarehouseDocuments.Add(document);
        dbContext.DocumentLines.Add(line.Value);
        if (difference is decimal adjustmentDifference)
        {
            dbContext.InventoryAdjustments.Add(InventoryAdjustment.Create(
                document.Id, null, AdjustmentKind.DirectCorrection, "Count variance").Value);
            dbContext.AdjustmentLines.Add(AdjustmentLine.Create(
                line.Value.Id, document.Id, adjustmentDifference, "Count variance").Value);
        }

        var attachment = DocumentAttachment.Create(Guid.NewGuid(), document.Id,
            AttachmentType.SignedOriginal, $"m7/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, seed.UserId, DateTime.UtcNow);
        dbContext.DocumentAttachments.Add(attachment);
        await dbContext.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", 2026).IsSuccess.ShouldBeTrue();

        // D-ADJ-01 (BDM v1.2.0): adjustments post straight from Draft â€” no Submitted step.
        // Opening (the only other user of this helper) keeps the shared Draft â†’ Submitted â†’ Posted flow.
        if (type != DocumentType.Adjustment)
        {
            document.Submit().IsSuccess.ShouldBeTrue();
        }

        await dbContext.SaveChangesAsync();
        return new SubmittedDocument(document.Id, document.RowVersion);
    }

    private async Task<SubmittedDocument> CreateDraftMultiMaterialAdjustmentAsync(
        M7Seed seed,
        Guid secondMaterialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, DocumentType.Adjustment, $"ADJ-MULTI-{suffix}");
        InventoryAdjustment adjustment = InventoryAdjustment.Create(
            document.Id, null, AdjustmentKind.DirectCorrection, "Two-material variance").Value;
        context.WarehouseDocuments.Add(document);
        context.InventoryAdjustments.Add(adjustment);

        foreach (Guid materialId in new[] { seed.MaterialId, secondMaterialId })
        {
            Material material = await context.Materials.SingleAsync(item => item.Id == materialId);
            DocumentLine line = DocumentLine.Create(
                Guid.NewGuid(), document.Id, materialId, DocumentLineType.Normal, 1m, seed.UnitId, 1m,
                null, null, null,
                provenance: DocumentLineProvenance.Create(
                    material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value).Value;
            context.DocumentLines.Add(line);
            context.AdjustmentLines.Add(AdjustmentLine.Create(
                line.Id, document.Id, 1m, "Surplus").Value);
        }

        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), document.Id, AttachmentType.SignedOriginal, $"m7/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, seed.UserId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        return new SubmittedDocument(document.Id, document.RowVersion);
    }

    private async Task<SubmittedDocument> CreateDraftDisposalAsync(M7Seed seed, Guid assetId, decimal difference = -1m)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, DocumentType.Adjustment, $"DIS-{suffix}");
        Material material = await dbContext.Materials.SingleAsync(item => item.Id == seed.MaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        Result<DocumentLine> line = DocumentLine.Create(Guid.NewGuid(), document.Id, seed.MaterialId,
            DocumentLineType.Asset, 1m, seed.UnitId, 1m, null, null, null, provenance: provenance);
        dbContext.WarehouseDocuments.Add(document);
        dbContext.DocumentLines.Add(line.Value);
        dbContext.InventoryAdjustments.Add(InventoryAdjustment.Create(
            document.Id, null, AdjustmentKind.Disposal, "Unserviceable asset").Value);
        dbContext.AdjustmentLines.Add(AdjustmentLine.Create(
            line.Value.Id, document.Id, difference, "Unserviceable asset", allowZero: true).Value);
        dbContext.DocumentLineAssetSelections.Add(DocumentLineAssetSelection.Create(
            Guid.NewGuid(), document.Id, line.Value.Id, assetId).Value);
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), document.Id,
            AttachmentType.SignedOriginal, $"m7/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, seed.UserId, DateTime.UtcNow);
        dbContext.DocumentAttachments.Add(attachment);
        await dbContext.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", 2026).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        return new SubmittedDocument(document.Id, document.RowVersion);
    }

    private async Task SubmitReversalAsync(M7Seed seed, Guid reversalId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument reversal = await context.WarehouseDocuments.SingleAsync(item => item.Id == reversalId);
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), reversal.Id, AttachmentType.SignedOriginal,
            $"m7/reversal/{suffix}.pdf", $"{suffix}.pdf", "application/pdf", 1, suffix,
            seed.UserId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        reversal.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        reversal.UpdatePaperReference($"REV-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        reversal.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
    }

    private async Task<int> GetPostedRowVersionAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments
            .Where(item => item.Id == documentId)
            .Select(item => item.RowVersion)
            .SingleAsync();
    }

    private async Task CreateAndPostAssetIssueAsync(M7Seed seed, Guid assetId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, DocumentType.Issue, $"ISS-{suffix}");
        Material material = await dbContext.Materials.SingleAsync(item => item.Id == seed.MaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        Result<DocumentLine> line = DocumentLine.Create(Guid.NewGuid(), document.Id, seed.MaterialId,
            DocumentLineType.Asset, 1m, seed.UnitId, 1m, null, null, null, provenance: provenance);
        dbContext.WarehouseDocuments.Add(document);
        dbContext.DocumentLines.Add(line.Value);
        dbContext.IssueTos.Add(IssueTo.Create(
            document.Id, PartyType.Site, seed.SiteId, "Operational issue").Value);
        dbContext.DocumentLineAssetSelections.Add(DocumentLineAssetSelection.Create(
            Guid.NewGuid(), document.Id, line.Value.Id, assetId).Value);
        var attachment = DocumentAttachment.Create(Guid.NewGuid(), document.Id,
            AttachmentType.SignedOriginal, $"m7/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 1, suffix, seed.UserId, DateTime.UtcNow);
        dbContext.DocumentAttachments.Add(attachment);
        await dbContext.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"P-{suffix}", 2026).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        Result<Guid> issuePost = await PostAsync(document.Id, document.RowVersion, seed.UserId);
        issuePost.IsSuccess.ShouldBeTrue(issuePost.IsFailure ? issuePost.Error.ToString() : null);
    }

    private Task StartHardFreezeAsync(M7Seed seed) => StartCountAsync(seed, FreezePolicy.HardFreeze);

    private async Task<Guid> CreatePlannedSelectedCountAsync(M7Seed seed, Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(),
            seed.WarehouseId,
            seed.UserId,
            InventoryCountType.Surprise,
            InventoryCountScopeType.SelectedMaterials,
            null,
            FreezePolicy.HardFreeze,
            DateTime.UtcNow, "Dock is sealed").Value;
        context.InventoryCounts.Add(count);
        context.InventoryCountScopeMaterials.Add(
            InventoryCountScopeMaterial.Create(Guid.NewGuid(), count.Id, materialId));
        await context.SaveChangesAsync();
        return count.Id;
    }

    private async Task<Guid> CreateSecondMaterialAsync(M7Seed seed)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Material existing = await context.Materials.SingleAsync(item => item.Id == seed.MaterialId);
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var material = Material.Create(
            Guid.NewGuid(),
            existing.FamilyId,
            seed.UnitId,
            $"Uncounted material {suffix}",
            null,
            $"UM{suffix}",
            MaterialKind.Consumable,
            TrackingType.Quantity,
            false,
            null);
        context.Materials.Add(material);
        await context.SaveChangesAsync();
        return material.Id;
    }

    private async Task<Guid> SeedClosedCountAsync(
        M7Seed seed,
        string? varianceReason = null,
        Guid? extraVarianceMaterialId = null)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), seed.WarehouseId, seed.UserId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Unplanned audit sweep").Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, seed.MaterialId, null, 1m).Value;
        line.RecordActual(2m);
        if (varianceReason is not null)
        {
            line.SetVarianceReason(varianceReason).IsSuccess.ShouldBeTrue();
        }
        if (extraVarianceMaterialId is { } extraMaterialId)
        {
            InventoryCountLine extraLine = InventoryCountLine.Create(
                Guid.NewGuid(), count.Id, extraMaterialId, null, 1m).Value;
            extraLine.RecordActual(2m);
            dbContext.InventoryCountLines.Add(extraLine);
        }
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

    private async Task<Guid> SeedClosedCountWithoutVarianceAsync(M7Seed seed)
    {
        // A closed count whose only live line has zero difference: there is no variance line at
        // all, so the posting predicate is vacuously satisfied by an empty adjustment draft.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), seed.WarehouseId, seed.UserId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Unplanned audit sweep").Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, seed.MaterialId, null, 1m).Value;
        line.RecordActual(1m);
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

    private async Task<Guid> SeedOpenCountWithVarianceAsync(M7Seed seed)
    {
        // A count that has variances recorded but has not been closed: creation must refuse it
        // exactly like posting does (InventoryAdjustmentErrors.CountSourceDrifted).
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), seed.WarehouseId, seed.UserId, InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, now, "Unplanned audit sweep").Value;
        InventoryCountLine line = InventoryCountLine.Create(Guid.NewGuid(), count.Id, seed.MaterialId, null, 1m).Value;
        line.RecordActual(2m);
        dbContext.InventoryCounts.Add(count);
        dbContext.InventoryCountLines.Add(line);
        await dbContext.SaveChangesAsync();
        count.Start(now).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        return count.Id;
    }

    private async Task GrantAdjustmentApiPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 adjustment api {roleId:N}", "Ø¯ÙˆØ± Ø§Ø®ØªØ¨Ø§Ø±ÙŠ", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentReverseId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(
            UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task GrantInventoryCountPlanAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 count planner {roleId:N}", "Ø¯ÙˆØ± Ø§Ø®ØªØ¨Ø§Ø±ÙŠ", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.CountPlanId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task StartCountAsync(M7Seed seed, FreezePolicy policy)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryCount count = InventoryCount.Plan(Guid.NewGuid(), seed.WarehouseId, seed.UserId,
            InventoryCountType.Surprise, InventoryCountScopeType.EntireWarehouse,
            null, policy, DateTime.UtcNow, policy == FreezePolicy.SoftFreeze ? null : "Unplanned audit sweep").Value;
        dbContext.InventoryCountLines.Add(InventoryCountLine.Create(
            Guid.NewGuid(), count.Id, seed.MaterialId, null, seed.AssetTracked ? 1m : 0m).Value);
        dbContext.InventoryCounts.Add(count);
        await dbContext.SaveChangesAsync();
        count.Start(DateTime.UtcNow.AddTicks(1)).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
    }

    private async Task<Result<Guid>> PostAsync(Guid documentId, int rowVersion, Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator coordinator = scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> result = await coordinator.PostAsync(
            documentId, rowVersion, userId, CancellationToken.None);
        return result.IsFailure
            ? Result.Failure<Guid>(result.Error)
            : result.Value.DocumentId;
    }

    private async Task<Result<PostingOutcome>> PostWithOutcomeAsync(
        Guid documentId,
        int rowVersion,
        Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator coordinator =
            scope.ServiceProvider.GetRequiredService<IDocumentPostingCoordinator>();
        return await coordinator.PostAsync(documentId, rowVersion, userId, CancellationToken.None);
    }

    private async Task GrantInventoryCountViewAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 freeze viewer {roleId:N}", "Ø¯ÙˆØ± Ø§Ø®ØªØ¨Ø§Ø±ÙŠ", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.CountViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(),
            userId,
            roleId,
            ScopeType.Warehouse,
            warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task GrantWarehouseDocumentCreateAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 reversal {roleId:N}", "Ø¯ÙˆØ± Ø§Ø®ØªØ¨Ø§Ø±ÙŠ", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentReverseId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task GrantWarehouseDocumentPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"M7 adjustment {roleId:N}", "Ø¯ÙˆØ± Ø§Ø®ØªØ¨Ø§Ø±ÙŠ", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
            // Adjustments are manager-only (D-ADJ-01): the write path also requires document.post.
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId),
            // The draft-create/update responses now carry the full detail shape, which the
            // GET-by-id query authorizes with the View permission (concealed as 404 otherwise).
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private sealed record M7Seed(Guid UserId, Guid SiteId, Guid WarehouseId, Guid UnitId, Guid MaterialId, bool AssetTracked);
    private sealed record SubmittedDocument(Guid Id, int RowVersion);
    private sealed record ActiveFreezeDto(Guid CountId, string FreezePolicy);
    private sealed record FreezeStatusDto(
        Guid WarehouseId,
        bool IsPostingBlocked,
        bool IsProvisional,
        bool HasSoftFreezeWarning,
        IReadOnlyList<ActiveFreezeDto> ActiveCounts);
    private sealed record PostingWarningDto(
        string Code,
        string Message,
        Guid CountId,
        Guid WarehouseId);
    private sealed record PostDocumentDto(
        Guid DocumentId,
        IReadOnlyList<PostingWarningDto> Warnings);
    private sealed record ApiErrorEnvelope(bool Success, ApiError Error);
    private sealed record ApiError(string Code);
    private sealed record ResourceIdDto(Guid Id);
    private sealed record WarehouseDocumentPolicyDto(IReadOnlyList<DocumentActionDto> Actions);
    private sealed record DocumentActionDto(string Action, bool Allowed, string Presentation, string? ReasonCode);
    private sealed record AdjustmentDetailsDto(
        Guid Id,
        Guid? CountId,
        string Status,
        string DocumentStatus,
        int RowVersion,
        IReadOnlyList<AdjustmentLineDto> Lines);
    private sealed record AdjustmentLineDto(Guid LineId, decimal Quantity, decimal Difference, string Reason);
    private sealed record AdjustmentListItemDto(
        Guid Id,
        string Status,
        string DocumentStatus,
        int LineCount,
        decimal TotalDifference);
}
