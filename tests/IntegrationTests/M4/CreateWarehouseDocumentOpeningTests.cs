using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Application.WarehouseDocuments.Create;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Web.Api;

namespace IntegrationTests.M4;

/// <summary>
/// The bare create route (<c>POST /warehouse-documents</c>) must not accept
/// <see cref="DocumentType.Opening"/>: an Opening created here carries no lines, so it
/// could never establish a balance, and every legitimate Opening is created through the
/// complete-draft endpoint which requires its opening as-of date. Before the guard the
/// request died with the raw <c>ck_warehouse_documents_opening_as_of_date_required</c>
/// CHECK constraint as an HTTP 500; it must now answer a 400 domain error.
/// </summary>
public sealed class CreateWarehouseDocumentOpeningTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CreateWarehouseDocumentOpeningTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task BareCreate_ShouldAnswerTheDomainValidationErrorInsteadOfAServerFailure_WhenDocumentTypeIsOpening()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId,
            documentType = "Opening"
        });

        // The defect this guards against: an Npgsql 23514 CHECK-constraint failure
        // answering 500 SERVER_FAILURE. The type rule is a request contract, so it
        // must answer the domain error, never a server failure.
        string rawBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawBody);
        rawBody.ShouldNotContain("SERVER_FAILURE");

        using var body = JsonDocument.Parse(rawBody);
        JsonElement error = body.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("VALIDATION_GENERAL");
        error.GetProperty("details").GetProperty("errors")[0].GetProperty("code").GetString()
            .ShouldBe(WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Code);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == warehouseId &&
            document.DocumentType == DocumentType.Opening)).ShouldBe(0);
    }

    [Fact]
    public async Task BareCreate_ShouldStillCreateANonOpeningDraft()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId,
            documentType = "Receiving"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == warehouseId &&
            document.DocumentType == DocumentType.Receiving)).ShouldBe(1);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task BareCreate_ShouldRejectMalformedOrEmptyIdempotencyKey(string key)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
        {
            Content = JsonContent.Create(new { warehouseId, documentType = "Receiving" })
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key).ShouldBeTrue();
        HttpResponseMessage response = await HttpClient.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.WarehouseId == warehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task BareCreate_ShouldReplayMatchingKeyAndConflictOnChangedBody()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);
        var key = Guid.NewGuid();

        async Task<HttpResponseMessage> Send(string documentType)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
            {
                Content = JsonContent.Create(new { warehouseId, documentType })
            };
            request.Headers.Add("Idempotency-Key", key.ToString("D"));
            return await HttpClient.SendAsync(request);
        }

        using HttpResponseMessage first = await Send("Receiving");
        using HttpResponseMessage replay = await Send("Receiving");
        using HttpResponseMessage conflictingReuse = await Send("Issue");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        conflictingReuse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var firstBody = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        using var replayBody = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        firstBody.RootElement.GetProperty("data").GetProperty("id").GetGuid()
            .ShouldBe(replayBody.RootElement.GetProperty("data").GetProperty("id").GetGuid());
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.WarehouseId == warehouseId)).ShouldBe(1);
    }

    [Fact]
    public async Task BareCreate_ConcurrentSameKeyRequests_ShouldCreateOneDraftAndReplayBoth()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);
        var key = Guid.NewGuid();

        async Task<HttpResponseMessage> SendAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
            {
                Content = JsonContent.Create(new { warehouseId, documentType = "Receiving" })
            };
            request.Headers.Add("Idempotency-Key", key.ToString("D"));
            return await HttpClient.SendAsync(request);
        }

        HttpResponseMessage[] responses = await Task.WhenAll(SendAsync(), SendAsync());
        using (responses[0])
        using (responses[1])
        {
            responses.ShouldAllBe(response => response.StatusCode == HttpStatusCode.Created);
            using var firstBody = JsonDocument.Parse(await responses[0].Content.ReadAsStringAsync());
            using var secondBody = JsonDocument.Parse(await responses[1].Content.ReadAsStringAsync());
            firstBody.RootElement.GetProperty("data").GetProperty("id").GetGuid()
                .ShouldBe(secondBody.RootElement.GetProperty("data").GetProperty("id").GetGuid());
        }

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.WarehouseId == warehouseId)).ShouldBe(1);
    }

    [Fact]
    public async Task BareCreate_StrictMode_ShouldRequireKeyAfterScopeAndReplayValidKey()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid scopedWarehouseId = await SeedWarehouseAsync();
        Guid outOfScopeWarehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, scopedWarehouseId);

        await using WebApplicationFactory<Program> strictFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.Configure<WarehouseDocumentIdempotencyOptions>(
                options => options.RequireKey = true)));
        using HttpClient strictClient = strictFactory.CreateClient();
        strictClient.BaseAddress = new Uri("http://localhost/api/v1/");
        strictClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        HttpResponseMessage concealed = await strictClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = outOfScopeWarehouseId,
            documentType = "Receiving"
        });
        concealed.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        HttpResponseMessage missing = await strictClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId = scopedWarehouseId,
            documentType = "Receiving"
        });
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var errorBody = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
        errorBody.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("WAREHOUSE_DOCUMENTS_IDEMPOTENCY_KEY_REQUIRED");

        var key = Guid.NewGuid();
        async Task<HttpResponseMessage> SendWithKeyAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "warehouse-documents")
            {
                Content = JsonContent.Create(new { warehouseId = scopedWarehouseId, documentType = "Receiving" })
            };
            request.Headers.Add("Idempotency-Key", key.ToString("D"));
            return await strictClient.SendAsync(request);
        }

        using HttpResponseMessage first = await SendWithKeyAsync();
        using HttpResponseMessage replay = await SendWithKeyAsync();
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        using var firstBody = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        using var replayBody = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        firstBody.RootElement.GetProperty("data").GetProperty("id").GetGuid()
            .ShouldBe(replayBody.RootElement.GetProperty("data").GetProperty("id").GetGuid());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document => document.WarehouseId == scopedWarehouseId)).ShouldBe(1);
        (await context.WarehouseDocuments.CountAsync(document => document.WarehouseId == outOfScopeWarehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task ZeroStockInitialization_ShouldSeparateCreatePermissionFromWarehouseScope()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid targetWarehouseId = await SeedWarehouseAsync();
        Guid otherWarehouseId = await SeedWarehouseAsync();
        Authenticate(tokens.AccessToken);

        HttpResponseMessage missingPermission = await HttpClient.PostAsJsonAsync(
            $"warehouses/{targetWarehouseId}/initialization", new { asOfDate = "2026-10-01" });
        missingPermission.StatusCode.ShouldBe(HttpStatusCode.Forbidden,
            await missingPermission.Content.ReadAsStringAsync());

        await GrantDocumentCreateAsync(userId, otherWarehouseId);
        HttpResponseMessage outOfScope = await HttpClient.PostAsJsonAsync(
            $"warehouses/{targetWarehouseId}/initialization", new { asOfDate = "2026-10-01" });
        var missingWarehouseId = Guid.NewGuid();
        HttpResponseMessage missingWarehouse = await HttpClient.PostAsJsonAsync(
            $"warehouses/{missingWarehouseId}/initialization", new { asOfDate = "2026-10-01" });
        outOfScope.StatusCode.ShouldBe(HttpStatusCode.NotFound, await outOfScope.Content.ReadAsStringAsync());
        missingWarehouse.StatusCode.ShouldBe(HttpStatusCode.NotFound, await missingWarehouse.Content.ReadAsStringAsync());
        string outOfScopeBody = await outOfScope.Content.ReadAsStringAsync();
        string missingWarehouseBody = await missingWarehouse.Content.ReadAsStringAsync();
        using var outOfScopeJson = JsonDocument.Parse(outOfScopeBody);
        using var missingWarehouseJson = JsonDocument.Parse(missingWarehouseBody);
        JsonElement outOfScopeError = outOfScopeJson.RootElement.GetProperty("error");
        JsonElement missingWarehouseError = missingWarehouseJson.RootElement.GetProperty("error");
        outOfScopeError.GetProperty("code").GetString().ShouldBe("WAREHOUSES_NOT_FOUND");
        outOfScopeError.GetProperty("code").GetString()
            .ShouldBe(missingWarehouseError.GetProperty("code").GetString());
        outOfScopeError.GetProperty("message").GetString()!.Replace(targetWarehouseId.ToString(), "{warehouseId}")
            .ShouldBe(missingWarehouseError.GetProperty("message").GetString()!
                .Replace(missingWarehouseId.ToString(), "{warehouseId}"));
        outOfScopeError.GetProperty("details").EnumerateObject().Select(item => item.Name).Order().ToArray()
            .ShouldBe(missingWarehouseError.GetProperty("details").EnumerateObject()
                .Select(item => item.Name).Order().ToArray());

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await context.WarehouseInitializationStates.CountAsync(item => item.WarehouseId == targetWarehouseId))
                .ShouldBe(0);
        }

        (Guid allowedUserId, AccessTokens allowedTokens) = await RegisterAndLoginAsync();
        await GrantDocumentCreateAsync(allowedUserId, targetWarehouseId);
        Authenticate(allowedTokens.AccessToken);
        HttpResponseMessage allowed = await HttpClient.PostAsJsonAsync(
            $"warehouses/{targetWarehouseId}/initialization", new { asOfDate = "2026-10-01" });
        allowed.StatusCode.ShouldBe(HttpStatusCode.Created, await allowed.Content.ReadAsStringAsync());

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Domain.WarehouseDocuments.WarehouseInitializationState state = await verificationContext
            .WarehouseInitializationStates.SingleAsync(item => item.WarehouseId == targetWarehouseId);
        state.Status.ShouldBe(InitializationStatus.Initialized);
        state.IsZeroStock.ShouldBeTrue();
    }

    private async Task GrantDocumentCreateAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Bare create role {roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId));
        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task<Guid> SeedWarehouseAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Bare create org {suffix}", $"BO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Bare create site {suffix}", $"BS{suffix}", null);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Bare create warehouse {suffix}", $"BW{suffix}", "Test", true);
        context.AddRange(organization, site, warehouse);
        await context.SaveChangesAsync();
        return warehouse.Id;
    }
}
