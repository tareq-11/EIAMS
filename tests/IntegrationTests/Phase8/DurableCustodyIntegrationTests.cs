using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Posting;
using Application.Custodies.GetCustodies;
using Application.Returns.GetEligibleItems;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DurableCustodyAllocations;
using Domain.DurableCustodies;
using Domain.DocumentLines;
using Domain.Employees;
using Domain.ExternalParties;
using Domain.IssueTos;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.ReceivingInfos;
using Domain.Permissions;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using IntegrationTests.Regression;
using IntegrationTests.Performance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SharedKernel;
using Web.Api.Controllers.Custodies;
using Web.Api.Infrastructure;

namespace IntegrationTests.Phase8;

public sealed class DurableCustodyIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public DurableCustodyIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task DurableAllocationHolderGuard_ShouldAllowExternalAndRejectMissingTargets()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Material material = await context.Materials.SingleAsync(item => item.Id == seed.NormalMaterialId);
            material.UpdateDetails(material.NameAr, material.NameEn, MaterialKind.Durable,
                TrackingType.Quantity, material.HasExpiry, material.Attributes);
            await context.SaveChangesAsync();
        }

        WarehouseDocument receiving = await CreateSubmittedDocumentAsync(
            seed, DocumentType.Receiving, seed.KeeperUserId, null, 5m);
        (await PostAsync(receiving.Id, seed.ManagerUserId)).IsSuccess.ShouldBeTrue();
        WarehouseDocument issue = await CreateSubmittedDocumentAsync(
            seed, DocumentType.Issue, seed.KeeperUserId, seed.EmployeeId, 2m);
        (await PostAsync(issue.Id, seed.ManagerUserId)).IsSuccess.ShouldBeTrue();

        var externalId = Guid.NewGuid();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.ExternalParties.Add(ExternalParty.Create(externalId, "External holder test", "EXT-HOLDER", null, null));
            await context.SaveChangesAsync();
            DurableCustodyAllocation allocation = await context.DurableCustodyAllocations
                .SingleAsync(item => item.IssueDocumentId == issue.Id);
            allocation.Transfer(PartyType.External, externalId, CustodyKind.Operational, DateTime.UtcNow)
                .IsSuccess.ShouldBeTrue();
            await context.SaveChangesAsync();

            ExternalParty externalParty = await context.ExternalParties.SingleAsync(item => item.Id == externalId);
            externalParty.SetStatus(Status.Inactive);
            DbUpdateException deactivateException = await Should.ThrowAsync<DbUpdateException>(
                () => context.SaveChangesAsync());
            deactivateException.InnerException.ShouldBeOfType<PostgresException>().ConstraintName
                .ShouldBe("trg_prevent_deactivating_held_external_party");

            PostgresException exception = await Should.ThrowAsync<PostgresException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE public.durable_custody_allocations SET holder_id = {Guid.NewGuid()} WHERE id = {allocation.Id}"));
            exception.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            exception.ConstraintName.ShouldBe("trg_validate_durable_allocation_holder");
        }
    }

    [Fact]
    public async Task DurableIssuePosting_Should_CreateTypedCustodyStateAndImmutableIssueHistory()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Material material = await context.Materials.SingleAsync(item => item.Id == seed.NormalMaterialId);
            material.UpdateDetails(
                material.NameAr, material.NameEn, MaterialKind.Durable, TrackingType.Quantity,
                material.HasExpiry, material.Attributes);
            await context.SaveChangesAsync();
        }

        WarehouseDocument receiving = await CreateSubmittedDocumentAsync(
            seed, DocumentType.Receiving, seed.KeeperUserId, null, 8m);
        Result<PostingOutcome> receipt = await PostAsync(receiving.Id, seed.ManagerUserId);
        receipt.IsSuccess.ShouldBeTrue(receipt.IsFailure ? receipt.Error.ToString() : null);

        WarehouseDocument issue = await CreateSubmittedDocumentAsync(
            seed, DocumentType.Issue, seed.KeeperUserId, seed.EmployeeId, 3m);
        Result<PostingOutcome> issueResult = await PostAsync(issue.Id, seed.ManagerUserId);
        issueResult.IsSuccess.ShouldBeTrue(issueResult.IsFailure ? issueResult.Error.ToString() : null);

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verification = verificationScope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        DurableCustodyAllocation allocation = await verification.DurableCustodyAllocations
            .SingleAsync(item => item.IssueDocumentId == issue.Id);
        allocation.MaterialId.ShouldBe(seed.NormalMaterialId);
        allocation.HolderType.ShouldBe(PartyType.Employee);
        allocation.HolderId.ShouldBe(seed.EmployeeId);
        allocation.ActiveQuantity.ShouldBe(3m);
        DurableCustodyHistory history = await verification.DurableCustodyHistories
            .SingleAsync(item => item.SubjectId == allocation.Id);
        history.SubjectType.ShouldBe(CustodySubjectType.MaterialQuantity);
        history.Action.ShouldBe(DurableCustodyAction.Issued);
        history.DocumentId.ShouldBe(issue.Id);
        decimal balance = await verification.InventoryBalances
            .Where(item => item.WarehouseId == seed.WarehouseId && item.MaterialId == seed.NormalMaterialId)
            .Select(item => item.Quantity).SingleAsync();
        balance.ShouldBe(5m);
    }

    [Fact]
    public async Task GetCustodies_Should_ReturnUnauthorized_WhenRequestHasNoToken()
    {
        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("custodies");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetCustodies_Should_ReturnCustodies_WhenAuthenticated()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Seed data
        Guid siteId = await SeedSiteAsync();
        Guid warehouseId = await SeedWarehouseAsync(siteId);
        await GrantEnterpriseAdministratorAsync(userId, warehouseId);
        Guid unitId = await SeedUnitOfMeasureAsync();
        Guid materialId = await SeedMaterialAsync(unitId, MaterialKind.Durable, TrackingType.Quantity);
        Guid employeeId = await SeedEmployeeAsync(siteId);
        Guid issueDocId = await SeedPostedIssueDocumentAsync(warehouseId, userId);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            for (int index = 0; index < 25; index++)
            {
                DurableCustodyAllocation allocation = DurableCustodyAllocation.Open(
                    Guid.NewGuid(),
                    materialId,
                    warehouseId,
                    PartyType.Employee,
                    employeeId,
                    CustodyKind.Personal,
                    issueDocId,
                    5m,
                    DateTime.UtcNow.AddSeconds(-index)).Value;

                dbContext.DurableCustodyAllocations.Add(allocation);
            }

            await dbContext.SaveChangesAsync();
        }

        // Act
        SqlCommandCounterInterceptor commandCounter =
            factory.Services.GetRequiredService<SqlCommandCounterInterceptor>();
        // Warm the same endpoint that is measured below; this removes startup/JIT noise
        // without turning the returns endpoint into a proxy for custody query cost.
        await HttpClient.GetAsync("custodies");
        commandCounter.Reset();
        HttpResponseMessage response = await HttpClient.GetAsync("custodies");

        // Assert
        string responseContent = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, responseContent);
        ApiResponse<IReadOnlyList<CustodyResponse>>? envelope =
            await response.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<CustodyResponse>>>();
        envelope.ShouldNotBeNull();
        envelope.Data.ShouldNotBeNull();
        envelope.Data.ShouldContain(c => c.MaterialId == materialId && c.IssuedQuantity == 5m);
        // The dotted policy performs one additional warehouse-scope authorization read.
        // Includes a separate global permission query so missing permission remains
        // distinguishable from an inaccessible original-issue warehouse.
        commandCounter.CommandCount.ShouldBeLessThanOrEqualTo(12);
    }

    [Fact]
    public async Task TransferCustody_Should_TransferDurableAllocation_ToNewHolder()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        Guid siteId = await SeedSiteAsync();
        Guid warehouseId = await SeedWarehouseAsync(siteId);
        await GrantEnterpriseAdministratorAsync(userId, warehouseId);
        Guid unitId = await SeedUnitOfMeasureAsync();
        Guid materialId = await SeedMaterialAsync(unitId, MaterialKind.Durable, TrackingType.Quantity);
        Guid employeeId = await SeedEmployeeAsync(siteId);
        Guid issueDocId = await SeedPostedIssueDocumentAsync(warehouseId, userId);

        var allocId = Guid.NewGuid();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DurableCustodyAllocation alloc = DurableCustodyAllocation.Open(
                allocId,
                materialId,
                warehouseId,
                PartyType.Employee,
                employeeId,
                CustodyKind.Personal,
                issueDocId,
                10m,
                DateTime.UtcNow).Value;

            dbContext.DurableCustodyAllocations.Add(alloc);
            await dbContext.SaveChangesAsync();
        }

        // Act: Transfer to site
        var transferRequest = new TransferCustodyRequest(
            CustodySubjectType.MaterialQuantity,
            PartyType.Site,
            siteId,
            CustodyKind.Operational,
            1,
            "Transfer to site storage");

        HttpResponseMessage transferResponse = await HttpClient.PostAsJsonAsync(
            $"custodies/{allocId}/transfer",
            transferRequest);

        string errorContent = await transferResponse.Content.ReadAsStringAsync();
        transferResponse.StatusCode.ShouldBe(HttpStatusCode.OK, errorContent);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DurableCustodyAllocation? updated = await dbContext.DurableCustodyAllocations
                .AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == allocId);

            updated.ShouldNotBeNull();
            updated.HolderType.ShouldBe(PartyType.Site);
            updated.HolderId.ShouldBe(siteId);
            updated.CustodyKind.ShouldBe(CustodyKind.Operational);
            updated.RowVersion.ShouldBe(2);

            bool historyExists = await dbContext.DurableCustodyHistories
                .AnyAsync(h => h.SubjectId == allocId && h.Action == Domain.DurableCustodies.DurableCustodyAction.Transferred);
            historyExists.ShouldBeTrue();

            Domain.DurableCustodies.DurableCustodyHistory history = await dbContext.DurableCustodyHistories
                .SingleAsync(h => h.SubjectId == allocId);
            PostgresException updateError = await Should.ThrowAsync<PostgresException>(async () =>
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE public.durable_custody_histories SET note = 'rewritten' WHERE id = {history.Id}"));
            updateError.SqlState.ShouldBe("55000");
            PostgresException deleteError = await Should.ThrowAsync<PostgresException>(async () =>
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM public.durable_custody_histories WHERE id = {history.Id}"));
            deleteError.SqlState.ShouldBe("55000");
            (await dbContext.DurableCustodyHistories.AnyAsync(h => h.Id == history.Id)).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task TransferCustody_Should_RejectMaterialQuantityOutsideAssignedWarehouse_WithoutMutation()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        Guid siteId = await SeedSiteAsync();
        Guid assignedWarehouseId = await SeedWarehouseAsync(siteId);
        Guid sourceWarehouseId = await SeedWarehouseAsync(siteId);
        await GrantEnterpriseAdministratorAsync(userId, assignedWarehouseId);
        Guid unitId = await SeedUnitOfMeasureAsync();
        Guid materialId = await SeedMaterialAsync(unitId, MaterialKind.Durable, TrackingType.Quantity);
        Guid employeeId = await SeedEmployeeAsync(siteId);
        Guid issueDocId = await SeedPostedIssueDocumentAsync(sourceWarehouseId, userId);
        var allocationId = Guid.NewGuid();

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DurableCustodyAllocation allocation = DurableCustodyAllocation.Open(
                allocationId,
                materialId,
                sourceWarehouseId,
                PartyType.Employee,
                employeeId,
                CustodyKind.Personal,
                issueDocId,
                10m,
                DateTime.UtcNow).Value;

            dbContext.DurableCustodyAllocations.Add(allocation);
            await dbContext.SaveChangesAsync();
        }

        var transferRequest = new TransferCustodyRequest(
            CustodySubjectType.MaterialQuantity,
            PartyType.Site,
            siteId,
            CustodyKind.Operational,
            1,
            "Cross-warehouse transfer must be denied");

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            $"custodies/{allocationId}/transfer",
            transferRequest);

        // Assert
        // B11: an allocation outside the caller's warehouse scope is masked as "not found", so it is
        // indistinguishable from an allocation that does not exist.
        string errorContent = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, errorContent);
        errorContent.ShouldContain("DURABLE_CUSTODY_ALLOCATION_NOT_FOUND");

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DurableCustodyAllocation? allocation = await dbContext.DurableCustodyAllocations
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == allocationId);

            allocation.ShouldNotBeNull();
            allocation.HolderType.ShouldBe(PartyType.Employee);
            allocation.HolderId.ShouldBe(employeeId);
            allocation.CustodyKind.ShouldBe(CustodyKind.Personal);
            allocation.RowVersion.ShouldBe(1);

            bool historyExists = await dbContext.DurableCustodyHistories
                .AnyAsync(history => history.SubjectId == allocationId);
            historyExists.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task GetReturnEligibleItems_Should_ReturnActiveAllocations_ForOriginalIssue()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        Guid siteId = await SeedSiteAsync();
        Guid warehouseId = await SeedWarehouseAsync(siteId);
        await GrantEnterpriseAdministratorAsync(userId, warehouseId);
        Guid unitId = await SeedUnitOfMeasureAsync();
        Guid materialId = await SeedMaterialAsync(unitId, MaterialKind.Durable, TrackingType.Quantity);
        Guid employeeId = await SeedEmployeeAsync(siteId);
        Guid issueDocId = await SeedPostedIssueDocumentAsync(warehouseId, userId);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            for (int i = 0; i < 25; i++)
            {
                DurableCustodyAllocation alloc = DurableCustodyAllocation.Open(
                    Guid.NewGuid(),
                    materialId,
                    warehouseId,
                    PartyType.Employee,
                    employeeId,
                    CustodyKind.Personal,
                    issueDocId,
                    8m + i,
                    DateTime.UtcNow.AddSeconds(-i)).Value;

                dbContext.DurableCustodyAllocations.Add(alloc);
            }
            await dbContext.SaveChangesAsync();
        }

        // Act
        SqlCommandCounterInterceptor commandCounter =
            factory.Services.GetRequiredService<SqlCommandCounterInterceptor>();
        commandCounter.Reset();

        HttpResponseMessage response = await HttpClient.GetAsync(
            $"returns/eligible-items?originalIssueDocumentId={issueDocId}&page=2&pageSize=10");

        // Assert
        string responseContent = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, responseContent);

        using var body = JsonDocument.Parse(responseContent);
        JsonElement root = body.RootElement;
        root.GetProperty("success").GetBoolean().ShouldBeTrue();

        JsonElement data = root.GetProperty("data");
        data.GetArrayLength().ShouldBe(10);

        JsonElement pagination = root.GetProperty("pagination");
        pagination.GetProperty("page").GetInt32().ShouldBe(2);
        pagination.GetProperty("page_size").GetInt32().ShouldBe(10);
        pagination.GetProperty("total_items").GetInt32().ShouldBe(25);
        pagination.GetProperty("total_pages").GetInt32().ShouldBe(3);
        pagination.GetProperty("has_previous_page").GetBoolean().ShouldBeTrue();
        pagination.GetProperty("has_next_page").GetBoolean().ShouldBeTrue();

        decimal[] expectedQuantities = [18m, 19m, 20m, 21m, 22m, 23m, 24m, 25m, 26m, 27m];
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            data[i].GetProperty("availableQuantity").GetDecimal().ShouldBe(expectedQuantities[i]);
        }

        // Includes separate global permission and warehouse-scope authorization reads.
        commandCounter.CommandCount.ShouldBeLessThanOrEqualTo(12);

        ApiResponse<IReadOnlyList<ReturnEligibleItemResponse>>? envelope =
            await response.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<ReturnEligibleItemResponse>>>();
        envelope.ShouldNotBeNull();
        envelope.Data.ShouldNotBeNull();
        envelope.Data.Count.ShouldBe(10);
    }

    [Fact]
    public async Task GetReturnEligibleItems_ShouldConcealUnknownAndOutOfScopeParentsBeforeBusinessErrors()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid siteId = await SeedSiteAsync();
        Guid allowedWarehouseId = await SeedWarehouseAsync(siteId);
        Guid outsideWarehouseId = await SeedWarehouseAsync(siteId);
        await GrantEnterpriseAdministratorAsync(userId, allowedWarehouseId);

        var outsideDraftReceiving = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), outsideWarehouseId, DocumentType.Receiving, $"OUTSIDE-{Guid.NewGuid():N}"[..20]);
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.WarehouseDocuments.Add(outsideDraftReceiving);
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);
        var unknownId = Guid.NewGuid();
        HttpResponseMessage unknown = await HttpClient.GetAsync(
            $"returns/eligible-items?originalIssueDocumentId={unknownId}&page=1&pageSize=10");
        HttpResponseMessage outside = await HttpClient.GetAsync(
            $"returns/eligible-items?originalIssueDocumentId={outsideDraftReceiving.Id}&page=1&pageSize=10");
        string unknownContent = await unknown.Content.ReadAsStringAsync();
        string outsideContent = await outside.Content.ReadAsStringAsync();
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound, unknownContent);
        outside.StatusCode.ShouldBe(HttpStatusCode.NotFound, outsideContent);
        using var unknownBody = JsonDocument.Parse(unknownContent);
        using var outsideBody = JsonDocument.Parse(outsideContent);
        unknownBody.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe(outsideBody.RootElement.GetProperty("error").GetProperty("code").GetString());
        unknownBody.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("WAREHOUSE_DOCUMENTS_NOT_FOUND");

        // A principal without document.view gets 403 before either unknown or out-of-scope lookup.
        var assetOnlyRoleId = Guid.NewGuid();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Roles.Add(Role.Create(assetOnlyRoleId, $"Asset-only {assetOnlyRoleId:N}", "دور اختباري", null));
            context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(assetOnlyRoleId, ScopeType.Warehouse));
            context.RolePermissions.Add(RolePermission.Create(assetOnlyRoleId, WellKnownDottedPermissions.AssetViewId));
            UserRoleScope assignment = await context.UserRoleScopes.SingleAsync(item => item.UserId == userId);
            assignment.ReplaceAssignment(assetOnlyRoleId, ScopeType.Warehouse, allowedWarehouseId);
            await context.SaveChangesAsync();
        }

        HttpResponseMessage denied = await HttpClient.GetAsync(
            $"returns/eligible-items?originalIssueDocumentId={unknownId}&page=1&pageSize=10");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
        HttpResponseMessage deniedOutside = await HttpClient.GetAsync(
            $"returns/eligible-items?originalIssueDocumentId={outsideDraftReceiving.Id}&page=1&pageSize=10");
        deniedOutside.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await deniedOutside.Content.ReadAsStringAsync());
    }

    private async Task GrantEnterpriseAdministratorAsync(Guid userId, Guid warehouseId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var roleId = Guid.NewGuid();
        dbContext.Roles.Add(Role.Create(roleId, $"Durable custody {roleId:N}", "دور اختباري", null));
        dbContext.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        dbContext.RolePermissions.AddRange(
            RolePermission.Create(roleId, WellKnownDottedPermissions.AssetViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.CustodyAssignId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.InventoryViewId),
            RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentViewId));
        await dbContext.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        dbContext.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await dbContext.SaveChangesAsync();
    }

    private async Task<WarehouseDocument> CreateSubmittedDocumentAsync(
        RegressionSeedData seed,
        DocumentType documentType,
        Guid createdBy,
        Guid? recipientEmployeeId,
        decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), seed.WarehouseId, documentType, $"P8-{documentType}-{suffix}");
        document.UpdatePaperReference($"P8-PAPER-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        Material material = await context.Materials.SingleAsync(item => item.Id == seed.NormalMaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        context.WarehouseDocuments.Add(document);
        context.DocumentLines.Add(DocumentLine.Create(
            Guid.NewGuid(), document.Id, material.Id, DocumentLineType.Normal,
            quantity, seed.UnitOfMeasureId, quantity, null, null, null,
            provenance: provenance).Value);
        if (documentType == DocumentType.Receiving)
        {
            context.ReceivingInfos.Add(ReceivingInfo.Create(
                document.Id, "Durable integration supplier", null, ReceivingType.Supplier).Value);
        }
        else if (documentType == DocumentType.Issue && recipientEmployeeId is Guid employeeId)
        {
            context.IssueTos.Add(IssueTo.Create(
                document.Id, PartyType.Employee, employeeId, "Durable issue integration test").Value);
        }

        await context.SaveChangesAsync();
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), document.Id, AttachmentType.SignedOriginal,
            $"p8/{suffix}.pdf", $"{suffix}.pdf", "application/pdf", 16, suffix,
            createdBy, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        return document;
    }

    private async Task<Result<PostingOutcome>> PostAsync(Guid documentId, Guid postedBy)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator coordinator = scope.ServiceProvider
            .GetRequiredService<IDocumentPostingCoordinator>();
        WarehouseDocument document = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .WarehouseDocuments.AsNoTracking().SingleAsync(item => item.Id == documentId);
        return await coordinator.PostAsync(
            documentId, document.RowVersion, postedBy, CancellationToken.None);
    }

    private async Task<Guid> SeedSiteAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var org = Organization.Create(Guid.NewGuid(), $"Org {suffix}", $"O{suffix}");
        dbContext.Organizations.Add(org);

        var site = Site.Create(Guid.NewGuid(), org.Id, $"Site {suffix}", $"S{suffix}", "Address");
        dbContext.Sites.Add(site);
        await dbContext.SaveChangesAsync();
        return site.Id;
    }

    private async Task<Guid> SeedWarehouseAsync(Guid siteId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var warehouse = Warehouse.Create(
            Guid.NewGuid(),
            siteId,
            $"Warehouse {suffix}",
            $"W{suffix}",
            "General",
            true,
            null);

        dbContext.Warehouses.Add(warehouse);
        await dbContext.SaveChangesAsync();
        return warehouse.Id;
    }

    private async Task<Guid> SeedUnitOfMeasureAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..6];
        var unit = UnitOfMeasure.Create(
            Guid.NewGuid(),
            $"Piece {suffix}",
            $"PCS{suffix}",
            "Pcs");

        dbContext.UnitsOfMeasure.Add(unit);
        await dbContext.SaveChangesAsync();
        return unit.Id;
    }

    private async Task<Guid> SeedMaterialAsync(Guid unitId, MaterialKind kind, TrackingType tracking)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Domain {suffix}", $"D{suffix}");
        var cat = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Cat {suffix}", $"C{suffix}");
        var family = MaterialFamily.Create(Guid.NewGuid(), cat.Id, $"Fam {suffix}", $"F{suffix}");

        dbContext.MaterialDomains.Add(domain);
        dbContext.MaterialCategories.Add(cat);
        dbContext.MaterialFamilies.Add(family);

        var material = Material.Create(
            Guid.NewGuid(),
            family.Id,
            unitId,
            "أداة معمرة",
            "Durable Tool",
            $"MAT-P8-{suffix}",
            kind,
            tracking,
            false,
            null);

        dbContext.Materials.Add(material);
        await dbContext.SaveChangesAsync();
        return material.Id;
    }

    private async Task<Guid> SeedEmployeeAsync(Guid siteId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        var orgUnit = OrganizationalUnit.Create(
            Guid.NewGuid(),
            siteId,
            null,
            $"Dept {suffix}",
            $"OU-{Guid.NewGuid():N}"[..16], OrganizationalUnitType.Department);
        dbContext.OrganizationalUnits.Add(orgUnit);

        var employee = Employee.Create(
            Guid.NewGuid(),
            orgUnit.Id,
            $"Employee {suffix}",
            $"EMP-{suffix}",
            "Technician",
            null,
            "+963931234567");

        dbContext.Employees.Add(employee);
        await dbContext.SaveChangesAsync();
        return employee.Id;
    }

    private async Task<Guid> SeedPostedIssueDocumentAsync(Guid warehouseId, Guid userId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var doc = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            warehouseId,
            DocumentType.Issue,
            $"ISSUE-P8-{Guid.NewGuid():N}"[..15]);

        doc.UpdatePaperReference("P-P8-001", 2026);
        dbContext.WarehouseDocuments.Add(doc);
        await dbContext.SaveChangesAsync();

        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(),
            doc.Id,
            AttachmentType.SignedOriginal,
            $"/storage/issue-{doc.Id}.pdf",
            "signed-issue.pdf",
            "application/pdf",
            1024,
            "hash-issue-123",
            userId,
            DateTime.UtcNow);

        dbContext.DocumentAttachments.Add(attachment);
        doc.SetSignedCopy(attachment.Id);
        doc.Submit();
        await dbContext.SaveChangesAsync();

        doc.MarkPosted(userId, DateTime.UtcNow);
        await dbContext.SaveChangesAsync();

        return doc.Id;
    }
}
