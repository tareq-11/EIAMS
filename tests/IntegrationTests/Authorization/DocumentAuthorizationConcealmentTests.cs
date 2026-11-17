using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.DocumentLines;
using Domain.Materials;
using Domain.ReceivingInfos;
using Domain.Roles;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Infrastructure.Database;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.Authorization;

/// <summary>
/// Covers the two approved receiving-workflow authorization changes:
/// F-03 - a warehouse manager owns the whole document lifecycle at warehouse scope, so the seeded
/// WH_MGR role now carries document.submit and document.revise; and
/// F-04 - the posting action conceals authorization behind 404 instead of 403.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class DocumentAuthorizationConcealmentTests : BaseIntegrationTest
{
    private const string WarehouseDocumentNotFoundCode = "WAREHOUSE_DOCUMENTS_NOT_FOUND";

    // Every code the scope-type rule only ever grants at Warehouse scope. A manager assigned at
    // Enterprise or Site must never receive any of them (D-RBAC-02/03).
    private static readonly string[] OperationalCodes =
    [
        "custody.assign",
        "document.create", "document.update", "document.submit", "document.revise",
        "document.post", "document.reject", "document.cancel", "document.reverse",
        "count.plan", "count.enter", "count.complete", "count.close"
    ];

    private readonly IntegrationTestWebAppFactory factory;

    public DocumentAuthorizationConcealmentTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    // F-03(b): a WH_MGR at warehouse scope can submit a Draft and can revise (return to draft) a
    // Rejected document. Both actions were 403 before the two grants were seeded.
    [Fact]
    public async Task WarehouseManagerAtWarehouse_Should_SubmitAndReviseDocuments()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await RegisterAndAssignAsync(WellKnownRoles.WarehouseManagerId, ScopeType.Warehouse, seed.WarehouseId);

        WarehouseDocument document = await SeedDraftAsync(seed);

        HttpResponseMessage submit = await PostDocumentActionAsync(
            document.Id, "submit", await ReadRowVersionAsync(document.Id));
        submit.StatusCode.ShouldBe(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        (await ReadStatusAsync(document.Id)).ShouldBe(DocumentStatus.Submitted);

        HttpResponseMessage reject = await PostDocumentActionAsync(
            document.Id, "reject", await ReadRowVersionAsync(document.Id));
        reject.StatusCode.ShouldBe(HttpStatusCode.OK, await reject.Content.ReadAsStringAsync());
        (await ReadStatusAsync(document.Id)).ShouldBe(DocumentStatus.Rejected);

        HttpResponseMessage revise = await PostDocumentActionAsync(
            document.Id, "return-to-draft", await ReadRowVersionAsync(document.Id));
        revise.StatusCode.ShouldBe(HttpStatusCode.OK, await revise.Content.ReadAsStringAsync());
        (await ReadStatusAsync(document.Id)).ShouldBe(DocumentStatus.Draft);
    }

    // F-03(c) + P1-01: the new grants must not leak into Enterprise/Site assignments. A manager
    // outside warehouse scope has no global operation permission and receives 403 consistently.
    [Theory]
    [InlineData(ScopeType.Site)]
    [InlineData(ScopeType.Enterprise)]
    public async Task WarehouseManagerOutsideWarehouseScope_Should_LackOperationalCodes_AndKeepNonPostWriteForbidden(
        ScopeType scopeType)
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        Guid? scopeId = scopeType == ScopeType.Site ? seed.SiteId : null;
        await RegisterAndAssignAsync(WellKnownRoles.WarehouseManagerId, scopeType, scopeId);

        HttpResponseMessage session = await HttpClient.GetAsync("auth/session");
        session.StatusCode.ShouldBe(HttpStatusCode.OK, await session.Content.ReadAsStringAsync());
        using var sessionBody = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        string[] codes = sessionBody.RootElement.GetProperty("data").GetProperty("permissionCodes")
            .EnumerateArray()
            .Select(code => code.GetString()!)
            .ToArray();

        codes.ShouldContain("document.view");
        codes.Intersect(OperationalCodes).ShouldBeEmpty(
            $"a {scopeType}-scoped manager received operational codes: {string.Join(", ", codes.Intersect(OperationalCodes))}");

        WarehouseDocument document = await SeedDraftAsync(seed);

        HttpResponseMessage submit = await PostDocumentActionAsync(
            document.Id, "submit", await ReadRowVersionAsync(document.Id));
        submit.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        HttpResponseMessage post = await PostDocumentActionAsync(
            document.Id, "post", await ReadRowVersionAsync(document.Id));
        post.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadStatusAsync(document.Id)).ShouldBe(DocumentStatus.Draft);
    }

    // P1-01: a WH_KEEPER posting a document in their own warehouse is authenticated and in scope,
    // but lacks the global document.post permission. Permission denial is 403 before resource lookup.
    [Fact]
    public async Task KeeperPostingOwnWarehouseDocument_Should_Return403_AndLeaveDocumentUnposted()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await RegisterAndAssignAsync(WellKnownRoles.WarehouseKeeperId, ScopeType.Warehouse, seed.WarehouseId);

        WarehouseDocument document = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [(seed.NormalMaterialId, DocumentLineType.Normal, 5m)]);

        HttpResponseMessage response = await PostDocumentActionAsync(
            document.Id, "post", await ReadRowVersionAsync(document.Id));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadErrorCodeAsync(response)).ShouldBe("WAREHOUSE_DOCUMENTS_FORBIDDEN");
        HttpResponseMessage missing = await PostDocumentActionAsync(Guid.NewGuid(), "post", 1);
        missing.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadErrorCodeAsync(missing)).ShouldBe("WAREHOUSE_DOCUMENTS_FORBIDDEN");
        (await ReadStatusAsync(document.Id)).ShouldBe(DocumentStatus.Submitted);
        (await CountStockMovementsAsync(document.Id)).ShouldBe(0);
    }

    // P1-01: with document.post globally but assigned to a different warehouse, existing and
    // nonexistent document ids use the same document-family 404 without revealing warehouse data.
    [Fact]
    public async Task UnauthorizedPost_Should_BeIndistinguishableFromPostingAMissingDocument()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await RegisterAndAssignAsync(WellKnownRoles.WarehouseManagerId, ScopeType.Warehouse, seed.DestinationWarehouseId);

        WarehouseDocument existing = await RegressionTestHelper.CreateAndSubmitDocumentAsync(
            factory.Services,
            seed.WarehouseId,
            DocumentType.Receiving,
            seed.KeeperUserId,
            [(seed.NormalMaterialId, DocumentLineType.Normal, 5m)]);
        var missingDocumentId = Guid.NewGuid();

        HttpResponseMessage existingResponse = await PostDocumentActionAsync(
            existing.Id, "post", await ReadRowVersionAsync(existing.Id));
        HttpResponseMessage missingResponse = await PostDocumentActionAsync(missingDocumentId, "post", 1);

        existingResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missingResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var existingBody = JsonDocument.Parse(await existingResponse.Content.ReadAsStringAsync());
        using var missingBody = JsonDocument.Parse(await missingResponse.Content.ReadAsStringAsync());
        JsonElement existingError = existingBody.RootElement.GetProperty("error");
        JsonElement missingError = missingBody.RootElement.GetProperty("error");

        existingError.GetProperty("code").GetString().ShouldBe(WarehouseDocumentNotFoundCode);
        existingError.GetProperty("code").GetString()
            .ShouldBe(missingError.GetProperty("code").GetString());

        // The only difference between the two bodies is the id the caller already supplied.
        existingError.GetProperty("message").GetString()
            .ShouldBe($"The warehouse document with the Id = '{existing.Id}' was not found");
        missingError.GetProperty("message").GetString()
            .ShouldBe($"The warehouse document with the Id = '{missingDocumentId}' was not found");
        ErrorKeys(existingError).ShouldBe(ErrorKeys(missingError));

        string rawExisting = existingBody.RootElement.ToString();
        rawExisting.ShouldNotContain(existing.WarehouseId.ToString());
        rawExisting.ShouldNotContain(existing.SystemReferenceNumber, Case.Insensitive);
        rawExisting.ShouldNotContain("Submitted", Case.Insensitive);
    }

    private static string[] ErrorKeys(JsonElement error) =>
        error.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();

    private async Task RegisterAndAssignAsync(Guid roleId, ScopeType scopeType, Guid? scopeId)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
            context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, scopeType, scopeId));
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);
    }

    private async Task<WarehouseDocument> SeedDraftAsync(RegressionSeedData seed)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            seed.WarehouseId,
            DocumentType.Receiving,
            $"SYS-{Guid.NewGuid():N}"[..15]);
        document.UpdatePaperReference($"PAPER-{Guid.NewGuid():N}"[..10], DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();

        Material material = await context.Materials.SingleAsync(item => item.Id == seed.NormalMaterialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion,
            material.MaterialKind,
            material.TrackingType,
            material.BaseUnitId).Value;
        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(),
            document.Id,
            seed.NormalMaterialId,
            DocumentLineType.Normal,
            5m,
            null,
            5m,
            null,
            null,
            null,
            provenance: provenance);
        line.IsSuccess.ShouldBeTrue();

        context.WarehouseDocuments.Add(document);
        context.DocumentLines.Add(line.Value);
        context.ReceivingInfos.Add(
            ReceivingInfo.Create(document.Id, "Concealment supplier", null, ReceivingType.Supplier).Value);
        await context.SaveChangesAsync();

        return document;
    }

    private Task<HttpResponseMessage> PostDocumentActionAsync(
        Guid documentId,
        string action,
        int expectedRowVersion) =>
        HttpClient.PostAsJsonAsync($"warehouse-documents/{documentId}/{action}", new { expectedRowVersion });

    private async Task<int> ReadRowVersionAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments
            .Where(document => document.Id == documentId)
            .Select(document => document.RowVersion)
            .SingleAsync();
    }

    private async Task<DocumentStatus> ReadStatusAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseDocuments
            .Where(document => document.Id == documentId)
            .Select(document => document.DocumentStatus)
            .SingleAsync();
    }

    private async Task<int> CountStockMovementsAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.StockMovements.CountAsync(movement => movement.DocumentId == documentId);
    }

    private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
