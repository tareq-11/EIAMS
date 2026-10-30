using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Warehouses;
using Domain.Common;
using Domain.MaterialDomains;
using Domain.Organizations;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.Warehouses;
using Infrastructure.Warehouses;
using Infrastructure.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;

namespace IntegrationTests.M2;

public sealed class WarehouseCapabilityMigrationPreflightTests
{
    [Fact]
    public async Task StartAsync_ShouldNotCreateScope_WhenCompatibilityModeIsDisabled()
    {
        var scopeFactory = new CountingScopeFactory();
        var preflight = new WarehouseCapabilityMigrationPreflight(
            scopeFactory,
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = false }),
            NullLogger<WarehouseCapabilityMigrationPreflight>.Instance);

        await preflight.StartAsync(CancellationToken.None);

        scopeFactory.CreateScopeCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task StartAsync_ShouldPassCleanAndInactiveRowsButFailActiveLegacyDisabledGrantWithoutWrites()
    {
        await using IntegrationTestWebAppFactory isolatedFactory = new();
        await isolatedFactory.InitializeAsync();
        var preflight = new WarehouseCapabilityMigrationPreflight(
            isolatedFactory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = true }),
            NullLogger<WarehouseCapabilityMigrationPreflight>.Instance);

        await preflight.StartAsync(CancellationToken.None);

        Guid inactiveWarehouseId = await AddWarehouseWithGrantAsync(isolatedFactory, active: false);
        int beforeInactivePass = await CountCapabilityRowsAsync(isolatedFactory, inactiveWarehouseId);
        await preflight.StartAsync(CancellationToken.None);
        (await CountCapabilityRowsAsync(isolatedFactory, inactiveWarehouseId)).ShouldBe(beforeInactivePass);

        Guid activeWarehouseId = await AddWarehouseWithGrantAsync(isolatedFactory, active: true);
        int beforeBlockedStart = await CountCapabilityRowsAsync(isolatedFactory, activeWarehouseId);
        await Should.ThrowAsync<InvalidOperationException>(() => preflight.StartAsync(CancellationToken.None));
        (await CountCapabilityRowsAsync(isolatedFactory, activeWarehouseId)).ShouldBe(beforeBlockedStart);
        (await CountCapabilityRowsAsync(isolatedFactory, inactiveWarehouseId)).ShouldBe(beforeInactivePass);
    }

    [Fact]
    public async Task ReactivatingLegacyDisabledWarehouse_ShouldRequireCapabilityReviewOnlyInCapabilityMode()
    {
        await using var isolatedFactory = new IntegrationTestWebAppFactory();
        await isolatedFactory.InitializeAsync();

        Guid blockedWarehouseId = await AddWarehouseWithGrantAsync(isolatedFactory, active: false);
        Guid legacyEnabledWarehouseId = await AddWarehouseAsync(isolatedFactory, canHoldStock: true, addGrant: true);
        Guid noGrantWarehouseId = await AddWarehouseAsync(isolatedFactory, canHoldStock: false, addGrant: false);
        Guid compatibilityWarehouseId = await AddWarehouseWithGrantAsync(isolatedFactory, active: false);
        Guid keeperId = await AddKeeperAsync(isolatedFactory, blockedWarehouseId);

        using HttpClient compatibilityClient = CreateClient(isolatedFactory);
        string administratorToken = await LoginAsync(compatibilityClient,
            IntegrationTestWebAppFactory.AdministratorUsername,
            IntegrationTestWebAppFactory.AdministratorPassword);
        compatibilityClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", administratorToken);

        await using WebApplicationFactory<Program> capabilityFactory = isolatedFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("WarehouseCapabilityMigration:UseOperationCapabilities", "true");
        });
        using HttpClient capabilityClient = CreateClient(capabilityFactory);
        capabilityClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", administratorToken);

        int initialVersion = await ReadWarehouseVersionAsync(isolatedFactory, blockedWarehouseId);
        int legacyEnabledVersion = await ReadWarehouseVersionAsync(isolatedFactory, legacyEnabledWarehouseId);
        int noGrantVersion = await ReadWarehouseVersionAsync(isolatedFactory, noGrantWarehouseId);
        int compatibilityVersion = await ReadWarehouseVersionAsync(isolatedFactory, compatibilityWarehouseId);
        initialVersion.ShouldBeGreaterThan(1);

        string keeperToken = await LoginAsync(compatibilityClient, "capability-transition-keeper",
            IntegrationTestWebAppFactory.AdministratorPassword);
        capabilityClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", keeperToken);
        using (HttpResponseMessage deniedByPermission = await SetWarehouseStatusAsync(
                   capabilityClient, blockedWarehouseId, Status.Active, initialVersion))
        {
            // Authorization precedes the migration gate; the keeper assignment intentionally has no manage grant.
            deniedByPermission.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Restore the authorized principal and confirm stale versions still win over the new transition rule.
        capabilityClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", administratorToken);
        using (HttpResponseMessage stale = await SetWarehouseStatusAsync(
                   capabilityClient, blockedWarehouseId, Status.Active, initialVersion + 1))
        {
            stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await ReadErrorCodeAsync(stale)).ShouldBe("WAREHOUSES_ROW_VERSION_MISMATCH");
        }

        using (HttpResponseMessage blocked = await SetWarehouseStatusAsync(
                   capabilityClient, blockedWarehouseId, Status.Active, initialVersion))
        {
            blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            using JsonDocument body = await JsonDocument.ParseAsync(await blocked.Content.ReadAsStreamAsync());
            JsonElement error = body.RootElement.GetProperty("error");
            error.GetProperty("code").GetString().ShouldBe("WAREHOUSES_CAPABILITY_REVIEW_REQUIRED");
            error.GetProperty("details").EnumerateObject().Select(item => item.Name)
                .ShouldBe(["warehouse_id"]);
            error.GetProperty("details").GetProperty("warehouse_id").GetGuid().ShouldBe(blockedWarehouseId);
        }

        (await ReadWarehouseStatusAndVersionAsync(isolatedFactory, blockedWarehouseId))
            .ShouldBe((Status.Inactive, initialVersion));

        // A second clean preflight confirms the denied request did not mutate eligibility state.
        var preflight = new WarehouseCapabilityMigrationPreflight(
            capabilityFactory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = true }),
            NullLogger<WarehouseCapabilityMigrationPreflight>.Instance);
        await preflight.StartAsync(CancellationToken.None);

        await SetCapabilityStatusAsync(isolatedFactory, blockedWarehouseId, Status.Inactive);
        using (HttpResponseMessage allowedAfterGrantDisabled = await SetWarehouseStatusAsync(
                   capabilityClient, blockedWarehouseId, Status.Active, initialVersion))
        {
            allowedAfterGrantDisabled.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Existing active grants do not block legacy-enabled warehouses in capability mode.
        using (HttpResponseMessage allowedLegacyEnabled = await SetWarehouseStatusAsync(
                   capabilityClient, legacyEnabledWarehouseId, Status.Active, legacyEnabledVersion))
        {
            allowedLegacyEnabled.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // No active grant means no latent operation becomes effective.
        using (HttpResponseMessage allowedWithoutGrant = await SetWarehouseStatusAsync(
                   capabilityClient, noGrantWarehouseId, Status.Active, noGrantVersion))
        {
            allowedWithoutGrant.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Deactivation remains available in capability mode, even when grants are active.
        await SetCapabilityStatusAsync(isolatedFactory, legacyEnabledWarehouseId, Status.Active);
        using (HttpResponseMessage deactivated = await SetWarehouseStatusAsync(
                   capabilityClient, legacyEnabledWarehouseId, Status.Inactive, legacyEnabledVersion + 1))
        {
            deactivated.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // The compatibility host continues to allow a legacy-disabled warehouse with grants.
        using (HttpResponseMessage compatibilityAllowed = await SetWarehouseStatusAsync(
                   compatibilityClient, compatibilityWarehouseId, Status.Active, compatibilityVersion))
        {
            compatibilityAllowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await using AsyncServiceScope scope = isolatedFactory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.Warehouses.AsNoTracking().SingleAsync(item => item.Id == blockedWarehouseId))
            .Status.ShouldBe(Status.Active);
        (await context.Warehouses.AsNoTracking().SingleAsync(item => item.Id == legacyEnabledWarehouseId))
            .Status.ShouldBe(Status.Inactive);
        (await context.Warehouses.AsNoTracking().SingleAsync(item => item.Id == noGrantWarehouseId))
            .Status.ShouldBe(Status.Active);
        (await context.Warehouses.AsNoTracking().SingleAsync(item => item.Id == compatibilityWarehouseId))
            .Status.ShouldBe(Status.Active);
        (await context.UserRoleScopes.AsNoTracking().AnyAsync(item => item.UserId == keeperId)).ShouldBeTrue();
    }

    private static async Task<Guid> AddWarehouseWithGrantAsync(
        IntegrationTestWebAppFactory factory,
        bool active)
        => await AddWarehouseAsync(factory, canHoldStock: false, addGrant: true, active: active);

    private static async Task<Guid> AddWarehouseAsync(
        IntegrationTestWebAppFactory factory,
        bool canHoldStock,
        bool addGrant,
        bool active = false)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Preflight Org {suffix}", $"PO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Preflight Site {suffix}", $"PS{suffix}", null);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Preflight Warehouse {suffix}", $"PW{suffix}", "Main", canHoldStock);
        if (!active)
        {
            warehouse.SetStatus(Status.Inactive);
        }
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Preflight Domain {suffix}", $"PD{suffix}");
        context.AddRange(organization, site, warehouse, domain);
        if (addGrant)
        {
            var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
            context.AddRange(capability,
                WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Receiving));
        }
        await context.SaveChangesAsync();
        return warehouse.Id;
    }

    private static async Task<Guid> AddKeeperAsync(IntegrationTestWebAppFactory factory, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var userId = Guid.NewGuid();
        context.Add(User.Create(userId, $"{userId:N}@example.test", "capability-transition-keeper",
            "Capability", "Keeper", passwordHasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword)));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, WellKnownRoles.WarehouseKeeperId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
        return userId;
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory)
    {
        HttpClient client = factory.CreateClient();
        client.BaseAddress = new Uri("http://localhost/api/v1/");
        return client;
    }

    private static async Task<string> LoginAsync(HttpClient client, string username, string password)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("auth/login", new { username, password });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return body.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static Task<HttpResponseMessage> SetWarehouseStatusAsync(
        HttpClient client,
        Guid warehouseId,
        Status status,
        int expectedRowVersion) => client.PutAsJsonAsync(
        $"warehouses/{warehouseId}/status",
        new { status = (int)status, expectedRowVersion });

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return body.RootElement.GetProperty("error").GetProperty("code").GetString();
    }

    private static async Task<int> ReadWarehouseVersionAsync(
        IntegrationTestWebAppFactory factory,
        Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.Warehouses.AsNoTracking().Where(item => item.Id == warehouseId)
            .Select(item => item.RowVersion).SingleAsync();
    }

    private static async Task<(Status Status, int RowVersion)> ReadWarehouseStatusAndVersionAsync(
        IntegrationTestWebAppFactory factory,
        Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse warehouse = await context.Warehouses.AsNoTracking().SingleAsync(item => item.Id == warehouseId);
        return (warehouse.Status, warehouse.RowVersion);
    }

    private static async Task SetCapabilityStatusAsync(
        IntegrationTestWebAppFactory factory,
        Guid warehouseId,
        Status status)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseCapability capability = await context.WarehouseCapabilities.SingleAsync(
            item => item.WarehouseId == warehouseId);
        capability.SetStatus(status);
        await context.SaveChangesAsync();
    }

    private static async Task<int> CountCapabilityRowsAsync(
        IntegrationTestWebAppFactory factory,
        Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.WarehouseCapabilities.CountAsync(item => item.WarehouseId == warehouseId) +
               await context.WarehouseCapabilityOperations.CountAsync(item =>
                   context.WarehouseCapabilities.Any(capability =>
                       capability.Id == item.CapabilityId && capability.WarehouseId == warehouseId));
    }

    private sealed class CountingScopeFactory : IServiceScopeFactory
    {
        public bool CreateScopeCalled { get; private set; }

        public IServiceScope CreateScope()
        {
            CreateScopeCalled = true;
            throw new InvalidOperationException("Compatibility mode must not create a database scope.");
        }
    }
}
