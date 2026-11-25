using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Posting;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.MaterialUnitConversions;
using Domain.Organizations;
using Domain.Permissions;
using Domain.ReceivingInfos;
using Domain.Roles;
using Domain.Sites;
using Domain.TransferInfos;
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
/// 3B end-to-end gate: a draft line freezes the catalog state it was written against, and submit
/// refuses to reinterpret the document after the catalog moved. Runs against the real PostgreSQL
/// schema, so the provenance columns and their check constraints are exercised too.
/// </summary>
public sealed class MaterialProvenanceDocumentApiTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public MaterialProvenanceDocumentApiTests(IntegrationTestWebAppFactory factory)
        : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task TransferLineAddChecksSourceOnly_ButSubmitRequiresDestinationCapability()
    {
        CatalogSeed seed = await SeedCatalogAsync(DocumentType.Transfer);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage added = await AddLineAsync(seed, seed.BaseUnitId, 2m, seed.RowVersion);
        added.StatusCode.ShouldBe(HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        Guid lineId = await ReadIdAsync(added);
        HttpResponseMessage updated = await UpdateLineAsync(
            seed, lineId, 3m, seed.BaseUnitId, await GetRowVersionAsync(seed.DocumentId));
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);

        HttpResponseMessage submitted = await SubmitAsync(seed.DocumentId, rowVersion);
        submitted.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await submitted.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(submitted)).ShouldBe("WAREHOUSE_CAPABILITIES_NOT_GRANTED");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Draft");
    }

    [Fact]
    public async Task TransferPostRejectsDestinationCapabilityRevokedAfterSubmission()
    {
        CatalogSeed seed = await SeedCatalogAsync(DocumentType.Transfer, includeDestinationCapability: true);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage added = await AddLineAsync(seed, seed.BaseUnitId, 2m, seed.RowVersion);
        added.StatusCode.ShouldBe(HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        HttpResponseMessage submitted = await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());

        await SetCapabilityStatusAsync(seed.DestinationWarehouseId, seed.MaterialDomainId, Domain.Common.Status.Inactive);
        await using (AsyncServiceScope postingScope = factory.Services.CreateAsyncScope())
        {
            IDocumentPostingCoordinator coordinator = postingScope.ServiceProvider
                .GetRequiredService<IDocumentPostingCoordinator>();
            Result<PostingOutcome> posted = await coordinator.PostAsync(
                seed.DocumentId, await GetRowVersionAsync(seed.DocumentId), userId, CancellationToken.None);
            posted.IsFailure.ShouldBeTrue();
            posted.Error.Code.ShouldBe("WarehouseCapabilities.NotGranted");
        }
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        (await CountStockMovementsAsync(seed.DocumentId)).ShouldBe(0);
    }

    [Fact]
    public async Task AddLine_Should_PersistSourceProvenance_WhenLineIsCreatedInAConvertedUnit()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid lineId = await ReadIdAsync(response);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DocumentLine line = await context.DocumentLines.AsNoTracking().SingleAsync(item => item.Id == lineId);
        line.SourceMaterialVersion.ShouldBe(1);
        line.SourceMaterialKind.ShouldBe(MaterialKind.Consumable);
        line.SourceTrackingType.ShouldBe(TrackingType.Quantity);
        line.SourceBaseUnitId.ShouldBe(seed.BaseUnitId);
        line.SourceConversionId.ShouldBe(seed.ConversionId);
        line.SourceConversionFactor.ShouldBe(12m);
        line.BaseQuantity.ShouldBe(24m);
    }

    [Fact]
    public async Task SubmitDocument_Should_ReturnConflict_WhenConversionFactorChangedAfterDraft()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        await ChangeConversionFactorAsync(seed.ConversionId, 15m);

        // Act
        HttpResponseMessage response = await SubmitAsync(seed.DocumentId, rowVersion);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("DOCUMENT_LINES_CONVERSION_PROVENANCE_CHANGED");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Draft");
        (await GetLineSourceFactorAsync(lineId)).ShouldBe(12m);
    }

    [Fact]
    public async Task SubmitDocument_Should_ReturnConflict_WhenClassificationChangedAfterDraft()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        await ChangeMaterialClassificationAsync(seed.MaterialId);

        // Act
        HttpResponseMessage response = await SubmitAsync(seed.DocumentId, rowVersion);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("DOCUMENT_LINES_MATERIAL_PROVENANCE_STALE");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Draft");
    }

    [Fact]
    public async Task SubmitDocument_Should_ReturnConflict_WhenMaterialNameChangesAfterDraft()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        (Guid catalogUserId, AccessTokens catalogTokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(catalogUserId);
        Authenticate(catalogTokens.AccessToken);

        HttpResponseMessage update = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}",
            new
            {
                nameAr = "اسم محدث",
                nameEn = "Renamed material",
                materialKind = "Consumable",
                trackingType = "Quantity",
                hasExpiry = false,
                attributes = (string?)null,
                expectedCatalogVersion = seed.CatalogVersion
            });
        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        Authenticate(tokens.AccessToken);
        HttpResponseMessage submit = await SubmitAsync(seed.DocumentId, rowVersion);

        submit.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(submit)).ShouldBe("DOCUMENT_LINES_MATERIAL_PROVENANCE_STALE");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Draft");
    }

    [Fact]
    public async Task PostDocument_Should_ReturnConflict_WhenMaterialNameChangesAfterSubmit()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid documentUserId, AccessTokens documentTokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(documentUserId, seed.WarehouseId);
        Authenticate(documentTokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        (await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId))).EnsureSuccessStatusCode();

        (Guid catalogUserId, AccessTokens catalogTokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(catalogUserId);
        Authenticate(catalogTokens.AccessToken);
        HttpResponseMessage rename = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}", new
            {
                nameAr = "اسم بعد الإرسال",
                nameEn = "Renamed after submit",
                materialKind = "Consumable",
                trackingType = "Quantity",
                hasExpiry = false,
                attributes = (string?)null,
                expectedCatalogVersion = seed.CatalogVersion
            });
        rename.StatusCode.ShouldBe(HttpStatusCode.OK, await rename.Content.ReadAsStringAsync());

        Authenticate(documentTokens.AccessToken);
        HttpResponseMessage post = await PostAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));

        post.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(post)).ShouldBe("DOCUMENT_LINES_MATERIAL_PROVENANCE_STALE");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        (await CountStockMovementsAsync(seed.DocumentId)).ShouldBe(0);
        (await GetLineSourceMaterialVersionAsync(lineId)).ShouldBe(seed.CatalogVersion);
    }

    [Fact]
    public async Task ReturnToDraftAndExplicitLineResave_ShouldRefreshMaterialVersionProvenance()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid documentUserId, AccessTokens documentTokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(documentUserId, seed.WarehouseId);
        Authenticate(documentTokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        (await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId))).EnsureSuccessStatusCode();

        (Guid catalogUserId, AccessTokens catalogTokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(catalogUserId);
        Authenticate(catalogTokens.AccessToken);
        HttpResponseMessage rename = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}", new
            {
                nameAr = "مادة مراجعة",
                nameEn = "Reviewed material",
                materialKind = "Consumable",
                trackingType = "Quantity",
                hasExpiry = false,
                attributes = (string?)null,
                expectedCatalogVersion = seed.CatalogVersion
            });
        rename.StatusCode.ShouldBe(HttpStatusCode.OK, await rename.Content.ReadAsStringAsync());

        Authenticate(documentTokens.AccessToken);
        HttpResponseMessage rejected = await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{seed.DocumentId}/reject",
            new { expectedRowVersion = await GetRowVersionAsync(seed.DocumentId), reason = "Review catalog change" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
        HttpResponseMessage returned = await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{seed.DocumentId}/return-to-draft",
            new { expectedRowVersion = await GetRowVersionAsync(seed.DocumentId), reason = "Review catalog change" });
        returned.StatusCode.ShouldBe(HttpStatusCode.OK, await returned.Content.ReadAsStringAsync());
        HttpResponseMessage resaved = await UpdateLineAsync(
            seed, lineId, 5m, seed.BaseUnitId, await GetRowVersionAsync(seed.DocumentId));
        resaved.StatusCode.ShouldBe(HttpStatusCode.OK, await resaved.Content.ReadAsStringAsync());
        (await GetLineSourceMaterialVersionAsync(lineId)).ShouldBe(seed.CatalogVersion + 1);

        HttpResponseMessage submitted = await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task StatusMutation_ShouldRequireExpectedVersion_AndRejectStaleNoOp()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage missingVersion = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/status", new { status = (int)MaterialStatus.Inactive });
        missingVersion.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        HttpResponseMessage changed = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/status",
            new { status = (int)MaterialStatus.Inactive, expectedCatalogVersion = seed.CatalogVersion });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());

        HttpResponseMessage staleNoOp = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/status",
            new { status = (int)MaterialStatus.Inactive, expectedCatalogVersion = seed.CatalogVersion });
        staleNoOp.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(staleNoOp)).ShouldBe("MATERIALS_CATALOG_VERSION_MISMATCH");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Material material = await context.Materials.AsNoTracking().SingleAsync(item => item.Id == seed.MaterialId);
        HttpResponseMessage staleDetailsNoOp = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}", new
            {
                nameAr = material.NameAr,
                nameEn = material.NameEn,
                materialKind = material.MaterialKind.ToString(),
                trackingType = material.TrackingType.ToString(),
                hasExpiry = material.HasExpiry,
                attributes = material.Attributes,
                expectedCatalogVersion = seed.CatalogVersion
            });
        staleDetailsNoOp.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(staleDetailsNoOp)).ShouldBe("MATERIALS_CATALOG_VERSION_MISMATCH");
    }

    [Fact]
    public async Task StatusMutation_ConcurrentWriters_ShouldReturnOneSuccessAndOneVersionConflict()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        Task<HttpResponseMessage> first = HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/status",
            new { status = (int)MaterialStatus.Inactive, expectedCatalogVersion = seed.CatalogVersion });
        Task<HttpResponseMessage> second = HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/status",
            new { status = (int)MaterialStatus.Archived, expectedCatalogVersion = seed.CatalogVersion });
        HttpResponseMessage[] results = await Task.WhenAll(first, second);

        results.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        results.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        HttpResponseMessage conflict = results.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(conflict)).ShouldBe("MATERIALS_CATALOG_VERSION_MISMATCH");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.Materials.Where(item => item.Id == seed.MaterialId)
            .Select(item => item.CatalogVersion).SingleAsync()).ShouldBe(seed.CatalogVersion + 1);
    }

    [Fact]
    public async Task SubmitDocument_Should_FailClosed_WhenLegacyDraftLineHasNoProvenance()
    {
        // Arrange: emulate a draft line written before 3B. All provenance columns are deliberately
        // cleared, which the database accepts as the explicit legacy state; submit must not infer
        // its meaning from today's material catalog.
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.document_lines
                SET source_material_version = NULL,
                    source_material_kind = NULL,
                    source_tracking_type = NULL,
                    source_base_unit_id = NULL
                WHERE id = {lineId}
                """);
        }

        // Act
        HttpResponseMessage response = await SubmitAsync(seed.DocumentId, rowVersion);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("DOCUMENT_LINES_PROVENANCE_NOT_CAPTURED");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Draft");
    }

    [Fact]
    public async Task SubmitDocument_Should_Succeed_AfterLineReCapturesChangedProvenance()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        await ChangeConversionFactorAsync(seed.ConversionId, 15m);
        (await UpdateLineAsync(seed, lineId, 2m, seed.SourceUnitId, rowVersion)).StatusCode
            .ShouldBe(HttpStatusCode.OK);

        // Act
        HttpResponseMessage response = await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        (await GetLineBaseQuantityAsync(lineId)).ShouldBe(30m);
    }

    [Fact]
    public async Task PostDocument_Should_ReturnConflictAndWriteNoMovement_WhenConversionFactorChangedAfterSubmit()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        (await SubmitAsync(seed.DocumentId, rowVersion)).EnsureSuccessStatusCode();
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        // The command-side lock refuses this edit while the document is submitted, so the catalog
        // change is made out of band to prove the post path re-validates the captured snapshot
        // instead of trusting the live conversion.
        await ChangeConversionFactorAsync(seed.ConversionId, 15m);

        // Act
        HttpResponseMessage response = await PostAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        (await ReadErrorCodeAsync(response)).ShouldBe("DOCUMENT_LINES_CONVERSION_PROVENANCE_CHANGED");
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        (await GetLineSourceFactorAsync(lineId)).ShouldBe(12m);
        (await CountStockMovementsAsync(seed.DocumentId)).ShouldBe(0);
    }

    [Fact]
    public async Task PostDocument_Should_Succeed_WhenCatalogIsUnchangedSinceSubmit()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        (await SubmitAsync(seed.DocumentId, rowVersion)).EnsureSuccessStatusCode();

        // Act
        HttpResponseMessage response = await PostAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Posted");
        (await GetLineBaseQuantityAsync(lineId)).ShouldBe(24m);
        (await CountStockMovementsAsync(seed.DocumentId)).ShouldBe(1);
    }

    [Fact]
    public async Task PostDocument_Should_PreserveCapturedFactor_WhenConversionLaterChangesFromTwelveToTen()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.SourceUnitId, 2m, seed.RowVersion));
        (await SubmitAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId))).EnsureSuccessStatusCode();
        (await PostAsync(seed.DocumentId, await GetRowVersionAsync(seed.DocumentId))).EnsureSuccessStatusCode();

        await ChangeConversionFactorAsync(seed.ConversionId, 10m);

        (await GetLineSourceFactorAsync(lineId)).ShouldBe(12m);
        (await GetLineBaseQuantityAsync(lineId)).ShouldBe(24m);
        (await CountStockMovementsAsync(seed.DocumentId)).ShouldBe(1);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.MaterialUnitConversions.Where(item => item.Id == seed.ConversionId)
            .Select(item => item.Factor).SingleAsync()).ShouldBe(10m);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "EF1002",
        Justification = "The trigger/function identifiers are generated hexadecimal GUIDs and the only embedded value is a Guid from this disposable integration fixture.")]
    public async Task ReplaceConversion_WhenReplacementInsertFails_ShouldKeepOldActiveAndUnchanged()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);
        string triggerName = $"fail_conversion_insert_{Guid.NewGuid():N}";
        string functionName = $"fail_conversion_insert_fn_{Guid.NewGuid():N}";
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlRawAsync($"""
                CREATE FUNCTION public.{functionName}() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.material_id = '{seed.MaterialId:D}'::uuid THEN
                        RAISE EXCEPTION 'test replacement insert failure';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER {triggerName} BEFORE INSERT ON public.material_unit_conversions
                FOR EACH ROW EXECUTE FUNCTION public.{functionName}();
                """);
        }

        try
        {
            HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
                $"catalog/materials/{seed.MaterialId}/unit-conversions/{seed.ConversionId}/replace",
                new { factor = 10m, expectedRowVersion = 1 });

            response.IsSuccessStatusCode.ShouldBeFalse();
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            MaterialUnitConversion oldConversion = await context.MaterialUnitConversions.AsNoTracking()
                .SingleAsync(item => item.Id == seed.ConversionId);
            oldConversion.Status.ShouldBe(MaterialUnitConversionStatus.Active);
            oldConversion.RowVersion.ShouldBe(1);
            oldConversion.Factor.ShouldBe(12m);
            (await context.MaterialUnitConversions.CountAsync(item =>
                item.MaterialId == seed.MaterialId && item.FromUnitId == seed.SourceUnitId &&
                item.Status == MaterialUnitConversionStatus.Active)).ShouldBe(1);
        }
        finally
        {
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {triggerName} ON public.material_unit_conversions");
            await context.Database.ExecuteSqlRawAsync($"DROP FUNCTION IF EXISTS public.{functionName}()");
        }
    }

    [Fact]
    public async Task GetConversionById_ShouldHideArchivedUnlessIncludeArchivedIsTrue()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);
        string route = $"catalog/materials/{seed.MaterialId}/unit-conversions/{seed.ConversionId}";

        HttpResponseMessage active = await HttpClient.GetAsync(route);
        active.StatusCode.ShouldBe(HttpStatusCode.OK, await active.Content.ReadAsStringAsync());
        using (JsonDocument body = await ReadJsonAsync(active))
        {
            JsonElement conversion = body.RootElement.GetProperty("data");
            conversion.GetProperty("factor").GetDecimal().ShouldBe(12m);
            conversion.GetProperty("status").GetString().ShouldBe("Active");
            conversion.GetProperty("rowVersion").GetInt32().ShouldBe(1);
        }

        HttpResponseMessage archived = await HttpClient.PostAsJsonAsync(
            $"{route}/archive", new { expectedRowVersion = 1 });
        archived.StatusCode.ShouldBe(HttpStatusCode.OK, await archived.Content.ReadAsStringAsync());

        HttpResponseMessage defaultRead = await HttpClient.GetAsync(route);
        defaultRead.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        HttpResponseMessage explicitFalse = await HttpClient.GetAsync($"{route}?includeArchived=false");
        explicitFalse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        HttpResponseMessage historical = await HttpClient.GetAsync($"{route}?includeArchived=true");
        historical.StatusCode.ShouldBe(HttpStatusCode.OK, await historical.Content.ReadAsStringAsync());
        using (JsonDocument body = await ReadJsonAsync(historical))
        {
            JsonElement conversion = body.RootElement.GetProperty("data");
            conversion.GetProperty("id").GetGuid().ShouldBe(seed.ConversionId);
            conversion.GetProperty("materialId").GetGuid().ShouldBe(seed.MaterialId);
            conversion.GetProperty("factor").GetDecimal().ShouldBe(12m);
            conversion.GetProperty("status").GetString().ShouldBe("Archived");
            conversion.GetProperty("rowVersion").GetInt32().ShouldBe(2);
        }

        HttpResponseMessage mismatchedMaterial = await HttpClient.GetAsync(
            $"catalog/materials/{Guid.NewGuid()}/unit-conversions/{seed.ConversionId}?includeArchived=true");
        mismatchedMaterial.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdateConversion_ConcurrentWritersWithSameVersion_ShouldReturnOneSuccessAndOneConflict()
    {
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        Task<HttpResponseMessage> first = HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/unit-conversions/{seed.ConversionId}",
            new { factor = 10m, expectedRowVersion = 1 });
        Task<HttpResponseMessage> second = HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}/unit-conversions/{seed.ConversionId}",
            new { factor = 11m, expectedRowVersion = 1 });
        HttpResponseMessage[] responses = await Task.WhenAll(first, second);

        responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        (await ReadErrorCodeAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Conflict)))
            .ShouldBe("MATERIAL_UNIT_CONVERSIONS_ROW_VERSION_MISMATCH");
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        List<MaterialUnitConversion> conversions = await context.MaterialUnitConversions.AsNoTracking()
            .Where(item => item.MaterialId == seed.MaterialId && item.FromUnitId == seed.SourceUnitId &&
                           item.Status == MaterialUnitConversionStatus.Active)
            .ToListAsync();
        conversions.Count.ShouldBe(1);
        conversions[0].RowVersion.ShouldBe(2);
        conversions[0].Factor.ShouldBeOneOf(10m, 11m);
    }

    [Fact]
    public async Task UpdateMaterial_Should_ReturnConflict_WhenClassificationChangesAfterDocumentIsSubmitted()
    {
        // Arrange
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid documentUserId, AccessTokens documentTokens) = await RegisterAndLoginAsync();
        await GrantDocumentPermissionsAsync(documentUserId, seed.WarehouseId);
        Authenticate(documentTokens.AccessToken);
        Guid lineId = await ReadIdAsync(await AddLineAsync(seed, seed.BaseUnitId, 5m, seed.RowVersion));
        int rowVersion = await GetRowVersionAsync(seed.DocumentId);
        (await SubmitAsync(seed.DocumentId, rowVersion)).EnsureSuccessStatusCode();
        (await GetStatusAsync(seed.DocumentId)).ShouldBe("Submitted");
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}",
            new
            {
                nameAr = "مادة",
                nameEn = "Material",
                materialKind = "Asset",
                trackingType = "Serial",
                hasExpiry = false,
                attributes = (string?)null,
                expectedCatalogVersion = seed.CatalogVersion
            });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("MATERIALS_CLASSIFICATION_LOCKED");
        (await GetLineSourceKindAsync(lineId)).ShouldBe(MaterialKind.Consumable);
    }

    [Fact]
    public async Task UpdateMaterial_Should_RejectIntegerClassificationEnum()
    {
        // Arrange
        // Only catalog authority is exercised here, and registration already assigns the enterprise
        // administrator (which owns materials:manage). A second, warehouse-scoped assignment for the
        // same user is impossible under the one-assignment-per-user invariant, and unnecessary.
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PutAsJsonAsync(
            $"catalog/materials/{seed.MaterialId}",
            new
            {
                nameAr = "مادة",
                nameEn = "Material",
                materialKind = 0,
                trackingType = 0,
                hasExpiry = false,
                attributes = (string?)null
            });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnitOfMeasure_Should_ServeStatusByName_NotAsAnOrdinal()
    {
        // WHY THIS TEST EXISTS. `UnitOfMeasureResponse.Status` was declared as the
        // `Status` enum while every other catalog response declared it as a
        // string. The catalog list is emitted through `Results.Ok`, which
        // serialises with the minimal-API `JsonOptions` and therefore bypasses the
        // MVC options the global `JsonStringEnumConverter` is registered on, so
        // units came out as `"status": 0` and everything else came out as
        // `"status": "Active"`. A client testing `status === 'Active'` therefore
        // saw no unit as active at all, which emptied every unit picker and made
        // material creation and unit conversions unreachable. Nothing caught it
        // because no test read this endpoint's body.
        //
        // The sibling assertion above is the mirror image of this one: a REQUEST
        // enum bound as an integer, and a RESPONSE enum now pinned to a name.
        CatalogSeed seed = await SeedCatalogAsync();
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await GrantCatalogPermissionsAsync(userId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage list = await HttpClient.GetAsync(
            $"catalog/units-of-measure?Page=1&PageSize=100");

        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());

        using var listDocument = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        JsonElement[] units = listDocument.RootElement.GetProperty("data").EnumerateArray().ToArray();

        units.ShouldNotBeEmpty("the seeded catalog always provisions a base unit");
        foreach (JsonElement unit in units)
        {
            JsonElement status = unit.GetProperty("status");

            // A string, not an ordinal: ValueKind.Number here is the regression.
            status.ValueKind.ShouldBe(
                JsonValueKind.String,
                $"unit '{unit.GetProperty("symbol").GetString()}' served status as " +
                $"{status.ValueKind}; the wire contract is the enum NAME.");

            status.GetString().ShouldBeOneOf("Active", "Inactive");
        }

        // The detail projection shares the DTO shape, so it must agree.
        HttpResponseMessage detail = await HttpClient.GetAsync($"catalog/units-of-measure/{seed.BaseUnitId}");
        detail.StatusCode.ShouldBe(HttpStatusCode.OK, await detail.Content.ReadAsStringAsync());

        using var detailDocument = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        JsonElement detailStatus = detailDocument.RootElement.GetProperty("data").GetProperty("status");
        detailStatus.ValueKind.ShouldBe(JsonValueKind.String);
        detailStatus.GetString().ShouldBeOneOf("Active", "Inactive");
    }

    private async Task<HttpResponseMessage> AddLineAsync(
        CatalogSeed seed,
        Guid unitId,
        decimal quantity,
        int expectedRowVersion) =>
        await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{seed.DocumentId}/lines",
            new
            {
                materialId = seed.MaterialId,
                quantity,
                unitId,
                unitPrice = (decimal?)null,
                batchNumber = (string?)null,
                expiryDate = (DateOnly?)null,
                openingType = (string?)null,
                expectedRowVersion
            });

    private async Task<HttpResponseMessage> UpdateLineAsync(
        CatalogSeed seed,
        Guid lineId,
        decimal quantity,
        Guid unitId,
        int expectedRowVersion) =>
        await HttpClient.PutAsJsonAsync(
            $"warehouse-documents/{seed.DocumentId}/lines/{lineId}",
            new
            {
                quantity,
                unitId,
                unitPrice = (decimal?)null,
                batchNumber = (string?)null,
                expiryDate = (DateOnly?)null,
                openingType = (string?)null,
                expectedRowVersion
            });

    private async Task<HttpResponseMessage> SubmitAsync(Guid documentId, int expectedRowVersion) =>
        await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{documentId}/submit",
            new { expectedRowVersion });

    private async Task<HttpResponseMessage> PostAsync(Guid documentId, int expectedRowVersion) =>
        await HttpClient.PostAsJsonAsync(
            $"warehouse-documents/{documentId}/post",
            new { expectedRowVersion });

    private async Task<int> CountStockMovementsAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.StockMovements.CountAsync(item => item.DocumentId == documentId);
    }

    private async Task SetCapabilityStatusAsync(Guid warehouseId, Guid domainId, Domain.Common.Status status)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseCapability capability = await context.WarehouseCapabilities.SingleAsync(item =>
            item.WarehouseId == warehouseId && item.MaterialDomainId == domainId);
        capability.SetStatus(status);
        await context.SaveChangesAsync();
    }

    private async Task<Guid> ReadIdAsync(HttpResponseMessage response)
    {
        using JsonDocument body = await ReadJsonAsync(response);
        return body.RootElement.GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = await ReadJsonAsync(response);
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

    private async Task<int> GetRowVersionAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments.Where(item => item.Id == documentId)
            .Select(item => item.RowVersion)
            .SingleAsync();
    }

    private async Task<string> GetStatusAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DocumentStatus status = await context.WarehouseDocuments.Where(item => item.Id == documentId)
            .Select(item => item.DocumentStatus)
            .SingleAsync();
        return status.ToString();
    }

    private async Task<decimal?> GetLineSourceFactorAsync(Guid lineId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.DocumentLines.Where(item => item.Id == lineId)
            .Select(item => item.SourceConversionFactor)
            .SingleAsync();
    }

    private async Task<decimal> GetLineBaseQuantityAsync(Guid lineId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.DocumentLines.Where(item => item.Id == lineId)
            .Select(item => item.BaseQuantity)
            .SingleAsync();
    }

    private async Task<MaterialKind?> GetLineSourceKindAsync(Guid lineId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.DocumentLines.Where(item => item.Id == lineId)
            .Select(item => item.SourceMaterialKind)
            .SingleAsync();
    }

    private async Task<int?> GetLineSourceMaterialVersionAsync(Guid lineId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.DocumentLines.Where(item => item.Id == lineId)
            .Select(item => item.SourceMaterialVersion)
            .SingleAsync();
    }

    private async Task ChangeConversionFactorAsync(Guid conversionId, decimal factor)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        MaterialUnitConversion conversion = await context.MaterialUnitConversions
            .SingleAsync(item => item.Id == conversionId);
        conversion.UpdateFactor(factor);
        await context.SaveChangesAsync();
    }

    private async Task ChangeMaterialClassificationAsync(Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Material material = await context.Materials.SingleAsync(item => item.Id == materialId);
        material.UpdateDetails("مادة", "Material", MaterialKind.Durable, TrackingType.Serial, false, null);
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Document lines are authorized at warehouse scope, so the role is scoped to the seeded
    /// warehouse; a user holds exactly one assignment, which is why the catalog flow below uses its
    /// own enterprise-scoped user.
    /// </summary>
    private async Task GrantDocumentPermissionsAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"3B document editor {roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentUpdateId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentSubmitId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentPostId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentReviseId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentRejectId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId));
        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Material writes are authorized at enterprise scope, so the seeded administrator role is
    /// assigned at enterprise scope (the same pattern as the M2 catalog API tests). A user holds
    /// exactly one assignment (1C invariant, <c>ux_user_role_scopes_user_id</c>), so this replaces
    /// whatever the user already had instead of adding a second row beside it.
    /// </summary>
    private async Task GrantCatalogPermissionsAsync(Guid userId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, WellKnownRoles.AdministratorId, ScopeType.Enterprise, null));
        await context.SaveChangesAsync();
    }

    private async Task<CatalogSeed> SeedCatalogAsync(
        DocumentType documentType = DocumentType.Receiving,
        bool includeDestinationCapability = false)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..12];
        var organization = Organization.Create(Guid.NewGuid(), $"Organization {suffix}", $"ORG{suffix}");
        Result<Site> siteResult = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null,
            documentType == DocumentType.Transfer ? "AMMAN" : null);
        siteResult.IsSuccess.ShouldBeTrue();
        Site site = siteResult.Value;
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Warehouse {suffix}", $"W{suffix}", "General", true);
        var destinationWarehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Destination {suffix}", $"D{suffix}", "General", true);
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Domain {suffix}", $"D{suffix}");
        var category = MaterialCategory.Create(
            Guid.NewGuid(), domain.Id, null, $"Category {suffix}", $"C{suffix}");
        var baseUnitId = Guid.NewGuid();
        var sourceUnitId = Guid.NewGuid();
        var family = MaterialFamily.Create(
            Guid.NewGuid(), category.Id, $"Family {suffix}", $"F{suffix}");
        var materialId = Guid.NewGuid();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouse.Id, documentType, $"DOC3B-{suffix}");
        document.UpdatePaperReference($"P-{suffix}", 2026);
        // Posting a document requires a signed original, and it can only be set while the document is
        // still a draft, so it is attached as part of the seed and counted in the seeded row version.
        // The fixture's bootstrap administrator is the uploader of record: the attachment owner is a
        // foreign key, and the seed deliberately creates no user of its own.
        Guid attachmentUploaderId = await context.Users
            .OrderBy(user => user.CreatedAtUtc)
            .Select(user => user.Id)
            .FirstAsync(cancellationToken: CancellationToken.None);
        var attachmentId = Guid.NewGuid();

        context.AddRange(organization, site, warehouse, destinationWarehouse, domain, category, family, document);
        if (documentType == DocumentType.Receiving)
        {
            context.ReceivingInfos.Add(ReceivingInfo.Create(
                document.Id, $"Supplier {suffix}", $"INV-{suffix}", ReceivingType.Supplier).Value);
        }
        // Without the capability the post path is blocked before it ever reaches the line checks, so
        // the seeded warehouse must be allowed to receive the seeded material's domain.
        var capabilityId = Guid.NewGuid();
        context.WarehouseCapabilities.Add(WarehouseCapability.Create(capabilityId, warehouse.Id, domain.Id));
        OperationType[] sourceOperations = documentType == DocumentType.Transfer
            ? [OperationType.Transfer, OperationType.Receiving]
            : [OperationType.Receiving];
        context.WarehouseCapabilityOperations.AddRange(sourceOperations.Select(operation =>
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capabilityId, operation)));
        if (includeDestinationCapability)
        {
            var destinationCapabilityId = Guid.NewGuid();
            context.WarehouseCapabilities.Add(WarehouseCapability.Create(
                destinationCapabilityId, destinationWarehouse.Id, domain.Id));
            context.WarehouseCapabilityOperations.AddRange(
                new[] { OperationType.Transfer, OperationType.Receiving, OperationType.Opening }
                    .Select(operation => WarehouseCapabilityOperation.Create(Guid.NewGuid(), destinationCapabilityId, operation)));
        }
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(baseUnitId, "Piece", "pc", "Count"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(sourceUnitId, "Box", "box", "Count"));
        var material = Material.Create(
            materialId, family.Id, baseUnitId, $"مادة {suffix}", $"Material {suffix}", $"M{suffix}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        context.Materials.Add(material);
        if (documentType == DocumentType.Transfer)
        {
            context.TransferInfos.Add(Domain.TransferInfos.TransferInfo.Create(
                document.Id, destinationWarehouse.Id, $"Replenishment {suffix}").Value);
        }
        var conversion = MaterialUnitConversion.Create(
            Guid.NewGuid(), materialId, sourceUnitId, baseUnitId, 12m);
        context.MaterialUnitConversions.Add(conversion);
        // The document and the attachment reference each other, so the draft is written first and the
        // signed original is linked in a second save.
        await context.SaveChangesAsync();

        context.DocumentAttachments.Add(DocumentAttachment.Create(
            attachmentId,
            document.Id,
            AttachmentType.SignedOriginal,
            $"m4-tests/{suffix}.pdf",
            $"{suffix}.pdf",
            "application/pdf",
            100,
            suffix,
            attachmentUploaderId,
            DateTime.UtcNow));
        document.SetSignedCopy(attachmentId);
        await context.SaveChangesAsync();

        return new CatalogSeed(
            document.Id,
            document.RowVersion,
            warehouse.Id,
            destinationWarehouse.Id,
            domain.Id,
            materialId,
            material.CatalogVersion,
            baseUnitId,
            sourceUnitId,
            conversion.Id);
    }

    private sealed record CatalogSeed(
        Guid DocumentId,
        int RowVersion,
        Guid WarehouseId,
        Guid DestinationWarehouseId,
        Guid MaterialDomainId,
        Guid MaterialId,
        int CatalogVersion,
        Guid BaseUnitId,
        Guid SourceUnitId,
        Guid ConversionId);
}
