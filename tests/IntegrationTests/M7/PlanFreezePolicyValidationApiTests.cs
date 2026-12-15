using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.Permissions;
using Domain.Roles;
using Domain.UserRoleScopes;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.M7;

/// <summary>
/// Decision (a)/(f): all three freeze policies are plannable at POST /inventory-counts.
/// HardFreeze and NoFreeze require a non-blank freezePolicyReason of at most 500 characters,
/// while SoftFreeze must not carry one; the violation carries the stable dotted codes of
/// <see cref="Domain.InventoryCounts.InventoryCountErrors"/> in the VALIDATION_GENERAL envelope
/// and no count row is written.
/// </summary>
public sealed class PlanFreezePolicyValidationApiTests : BaseIntegrationTest
{
    private const string ReasonHardFreeze = "Stock is quarantined for recall";
    private readonly IntegrationTestWebAppFactory factory;

    public PlanFreezePolicyValidationApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Theory]
    [InlineData("HardFreeze")]
    [InlineData("NoFreeze")]
    public async Task Plan_ShouldAcceptHardOrNoFreeze_WithRequiredReason(string freezePolicy)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy,
            freezePolicyReason = ReasonHardFreeze
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Guid countId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Domain.InventoryCounts.InventoryCount count = await context.InventoryCounts.SingleAsync(item => item.Id == countId);
        Enum.Parse<Domain.Common.FreezePolicy>(freezePolicy).ShouldBe(count.FreezePolicy);
        count.FreezePolicyReason.ShouldBe(ReasonHardFreeze);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Plan_ShouldRejectHardFreeze_WithoutReason(string? freezePolicyReason)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "HardFreeze",
            freezePolicyReason
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        await AssertValidationErrorAsync(response,
            "InventoryCounts.FreezePolicyReasonRequired");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryCounts.CountAsync(count => count.WarehouseId == seed.WarehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task Plan_ShouldRejectNonSoftFreeze_WhenReasonExceeds500Characters()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "NoFreeze",
            freezePolicyReason = new string('م', 501)
        });

        string responseBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, responseBody);
        responseBody.ShouldContain("لا يمكن أن يتجاوز نص السبب 500 حرف.");
        await AssertValidationErrorAsync(response,
            "InventoryCounts.ReasonTooLong");
    }

    [Fact]
    public async Task Plan_ShouldRejectSoftFreeze_WhenItCarriesAReason()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            freezePolicyReason = "Must not carry a reason"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        await AssertValidationErrorAsync(response,
            "InventoryCounts.FreezePolicyReasonNotAllowed");
    }

    [Fact]
    public async Task Plan_ShouldAcceptSoftFreeze_WithoutReason()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Guid countId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Domain.InventoryCounts.InventoryCount count = await context.InventoryCounts.SingleAsync(item => item.Id == countId);
        count.FreezePolicy.ShouldBe(Domain.Common.FreezePolicy.SoftFreeze);
        count.FreezePolicyReason.ShouldBeNull();
    }

    /// <summary>
    /// X3: the count request bodies are closed contracts. An unknown top-level key is
    /// answered with the house's validation envelope (400 REQUEST_VALIDATION_FAILED) and
    /// no count row is written. The payload is otherwise valid, so the refusal can only
    /// come from the unknown key - and the envelope names it.
    /// </summary>
    [Fact]
    public async Task Plan_ShouldReject_AnUnknownBodyKey()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            notes = "an unknown key"
        });

        await AssertUnknownKeyRejectedAsync(response, "notes");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryCounts.CountAsync(count => count.WarehouseId == seed.WarehouseId)).ShouldBe(0);
    }

    /// <summary>
    /// F-04: an unknown key must be refused whatever the transfer encoding is. A length-less
    /// (chunked) request must not skip the closed-body check.
    /// </summary>
    [Fact]
    public async Task Plan_ShouldReject_AnUnknownBodyKey_InAChunkedBody()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        string payload = JsonSerializer.Serialize(new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            notes = "an unknown key"
        });
        using var content = new StreamContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload)));
        content.Headers.ContentLength = null;
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpRequestMessage request = new(HttpMethod.Post, "inventory-counts") { Content = content };
        HttpResponseMessage response = await HttpClient.SendAsync(request);

        await AssertUnknownKeyRejectedAsync(response, "notes");
    }

    /// <summary>
    /// F-04: a non-JSON content type must not skip the closed-body check either.
    /// </summary>
    [Fact]
    public async Task Plan_ShouldReject_AnUnknownBodyKey_WithoutAJsonContentType()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        string payload = JsonSerializer.Serialize(new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            notes = "an unknown key"
        });
        using var content = new StringContent(payload, System.Text.Encoding.UTF8, "text/plain");
        using HttpRequestMessage request = new(HttpMethod.Post, "inventory-counts") { Content = content };
        HttpResponseMessage response = await HttpClient.SendAsync(request);

        await AssertUnknownKeyRejectedAsync(response, "notes");
    }

    /// <summary>
    /// F-05: the filter inspects a bounded part of the body. A body above that cap is refused
    /// with the validation envelope instead of being materialised, with a known length and
    /// without one.
    /// </summary>
    [Fact]
    public async Task Plan_ShouldReject_ABodyLargerThanTheInspectedLimit()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        string payload = JsonSerializer.Serialize(new
        {
            warehouseId = seed.WarehouseId,
            countType = "Scheduled",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze",
            notes = new string('x', 2 * 1024 * 1024)
        });
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(payload);

        using (var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"))
        using (HttpRequestMessage request = new(HttpMethod.Post, "inventory-counts") { Content = content })
        {
            HttpResponseMessage response = await HttpClient.SendAsync(request);
            await AssertOversizedBodyRejectedAsync(response);
        }

        using (var content = new StreamContent(new MemoryStream(bytes)))
        {
            content.Headers.ContentLength = null;
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using HttpRequestMessage request = new(HttpMethod.Post, "inventory-counts") { Content = content };
            HttpResponseMessage response = await HttpClient.SendAsync(request);
            await AssertOversizedBodyRejectedAsync(response);
        }
    }

    /// <summary>
    /// F-05: a malformed body must be reported as a malformed body, not as a MISSING body:
    /// the filter must leave the request stream where the model binder expects it.
    /// </summary>
    [Fact]
    public async Task AMalformedBody_ShouldNotBeReportedAsAMissingBody()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        using var content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");
        using HttpRequestMessage request = new(HttpMethod.Post, "inventory-counts") { Content = content };
        HttpResponseMessage response = await HttpClient.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        body.ShouldNotContain("non-empty request body");
    }

    /// <summary>
    /// The refusal must name the offending key, so the assertion cannot pass on the status
    /// code alone.
    /// </summary>
    private static async Task AssertUnknownKeyRejectedAsync(HttpResponseMessage response, string key)
    {
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        using var document = JsonDocument.Parse(body);
        JsonElement error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("REQUEST_VALIDATION_FAILED");
        string[] messages = error.GetProperty("details").GetProperty("body")
            .EnumerateArray()
            .Select(message => message.GetString() ?? string.Empty)
            .ToArray();
        messages.ShouldHaveSingleItem();
        messages[0].ShouldContain(key);
    }

    private static async Task AssertOversizedBodyRejectedAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        using var document = JsonDocument.Parse(body);
        JsonElement error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("REQUEST_VALIDATION_FAILED");
        string[] messages = error.GetProperty("details").GetProperty("body")
            .EnumerateArray()
            .Select(message => message.GetString() ?? string.Empty)
            .ToArray();
        messages.ShouldHaveSingleItem();
        messages[0].ShouldContain("يتجاوز حجم جسم الطلب");
        messages[0].ShouldContain("1024 KiB");
    }

    private async Task AssertValidationErrorAsync(
        HttpResponseMessage response,
        string expectedErrorCode)
    {
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        JsonElement error = body.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("VALIDATION_GENERAL");
        JsonElement failures = error.GetProperty("details").GetProperty("errors");
        failures.ValueKind.ShouldBe(JsonValueKind.Array);
        JsonElement[] freezeFailures = failures.EnumerateArray()
            .Where(failure => failure.GetProperty("code").GetString() == expectedErrorCode)
            .ToArray();
        freezeFailures.ShouldHaveSingleItem();
    }

    private async Task<FreezeSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Domain.Organizations.Organization.Create(Guid.NewGuid(), $"Freeze org {suffix}", $"FO{suffix}");
        var site = Domain.Sites.Site.Create(Guid.NewGuid(), organization.Id, $"Freeze site {suffix}", $"FS{suffix}", null);
        var warehouse = Domain.Warehouses.Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Freeze warehouse {suffix}", $"FW{suffix}", "Main", true);
        var unit = Domain.UnitsOfMeasure.UnitOfMeasure.Create(Guid.NewGuid(), $"Freeze unit {suffix}", $"FU{suffix}", "Count");
        var domain = Domain.MaterialDomains.MaterialDomain.Create(Guid.NewGuid(), $"Freeze domain {suffix}", $"FD{suffix}");
        var category = Domain.MaterialCategories.MaterialCategory.Create(
            Guid.NewGuid(), domain.Id, null, $"Freeze category {suffix}", $"FC{suffix}");
        var family = Domain.MaterialFamilies.MaterialFamily.Create(
            Guid.NewGuid(), category.Id, $"Freeze family {suffix}", $"FF{suffix}");
        var material = Domain.Materials.Material.Create(
            Guid.NewGuid(), family.Id, unit.Id, $"Freeze material {suffix}", null, $"FM{suffix}",
            Domain.Materials.MaterialKind.Consumable, Domain.Materials.TrackingType.Quantity, false, null);
        var capability = Domain.WarehouseCapabilities.WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
        context.AddRange(organization, site, warehouse, unit, domain, category, family, material, capability,
            Domain.WarehouseCapabilityOperations.WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, Domain.Common.OperationType.Count));
        await context.SaveChangesAsync();
        return new FreezeSeed(warehouse.Id, material.Id);
    }

    private async Task GrantPlanPermissionAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Freeze planner {roleId:N}", "دور اختبار تخطيط", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.CountPlanId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private sealed record FreezeSeed(Guid WarehouseId, Guid MaterialId);
}

