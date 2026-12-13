using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Users.Login;
using Infrastructure.Authentication;
using Infrastructure.Database;
using Domain.Common;
using Domain.Roles;
using Domain.UserRoleScopes;
using Domain.Users;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedKernel;
using Web.Api;

namespace IntegrationTests.Security;

[Collection(nameof(IntegrationTestCollection))]
public sealed class LoginFailureWindowIntegrationTests(IntegrationTestWebAppFactory factory)
{
    [Fact]
    public async Task LoginFailures_ShouldPersistAcrossHostRecreationAndExpireWithoutExtendingOnBlockedAttempts()
    {
        string username = $"login-window-{Guid.NewGuid():N}";
        await SeedUserAsync(username);
        // Anchor the clock to real UTC: the shared fixture's login failure cleanup worker runs on
        // the real clock and would delete counters that already look expired.
        var clock = new MutableDateTimeProvider(RealUtcNow());
        GenericFailure? genericFailure = null;

        using (WebApplicationFactory<Program> firstFactory = CreateFactory(clock))
        using (HttpClient firstClient = CreateClient(firstFactory))
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using HttpResponseMessage wrongPassword = await LoginAsync(
                    firstClient, username, "WrongPassword1!", "198.51.100.10");
                wrongPassword.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                genericFailure ??= await ReadGenericFailureAsync(wrongPassword);
            }

            using HttpResponseMessage allowedSuccess = await LoginAsync(
                firstClient, username, IntegrationTestWebAppFactory.AdministratorPassword, "198.51.100.20");
            allowedSuccess.StatusCode.ShouldBe(HttpStatusCode.OK,
                await allowedSuccess.Content.ReadAsStringAsync());

            for (int attempt = 0; attempt < 5; attempt++)
            {
                using HttpResponseMessage wrongPassword = await LoginAsync(
                    firstClient, username, "WrongPassword1!", $"203.0.113.{attempt + 1}");
                wrongPassword.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }

            using HttpResponseMessage sixthCorrect = await LoginAsync(
                firstClient, username, IntegrationTestWebAppFactory.AdministratorPassword, "192.0.2.77");
            sixthCorrect.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ReadGenericFailureAsync(sixthCorrect)).ShouldBe(genericFailure);
        }

        // A newly created host and request scope still observe the committed PostgreSQL counter.
        using WebApplicationFactory<Program> recreatedFactory = CreateFactory(clock);
        using HttpClient recreatedClient = CreateClient(recreatedFactory);
        using HttpResponseMessage stillBlocked = await LoginAsync(
            recreatedClient, username, IntegrationTestWebAppFactory.AdministratorPassword, "192.0.2.99");
        stillBlocked.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadGenericFailureAsync(stillBlocked)).ShouldBe(genericFailure);

        clock.Advance(TimeSpan.FromMinutes(15));
        using HttpResponseMessage afterExpiry = await LoginAsync(
            recreatedClient, username, IntegrationTestWebAppFactory.AdministratorPassword, null);
        afterExpiry.StatusCode.ShouldBe(HttpStatusCode.OK,
            await afterExpiry.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ConcurrentFailuresForOnePair_ShouldNotLoseCountsOrAllowAValidSixthAttempt()
    {
        string username = $"login-concurrent-{Guid.NewGuid():N}";
        await SeedUserAsync(username);
        // Anchor the clock to real UTC: the shared fixture's login failure cleanup worker runs on
        // the real clock and would delete counters that already look expired.
        var clock = new MutableDateTimeProvider(RealUtcNow());
        using WebApplicationFactory<Program> testFactory = CreateFactory(clock);
        using HttpClient client = CreateClient(testFactory);

        Task<HttpStatusCode>[] failures = Enumerable.Range(0, 10)
            .Select(async index =>
            {
                using HttpResponseMessage response = await LoginAsync(
                    client, username, "WrongPassword1!", $"198.51.100.{index + 1}");
                return response.StatusCode;
            })
            .ToArray();
        (await Task.WhenAll(failures)).ShouldAllBe(status => status == HttpStatusCode.NotFound);

        using HttpResponseMessage correctAfterConcurrency = await LoginAsync(
            client, username, IntegrationTestWebAppFactory.AdministratorPassword, "203.0.113.200");
        correctAfterConcurrency.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _ = await ReadGenericFailureAsync(correctAfterConcurrency);
    }

    [Fact]
    public async Task Login_ShouldIsolateCountersByTrustedRemoteIpAndNormalizedUsername()
    {
        string username = $"login-ip-{Guid.NewGuid():N}";
        string otherUsername = $"login-ip-other-{Guid.NewGuid():N}";
        await SeedUserAsync(username);
        await SeedUserAsync(otherUsername);
        // Anchor the clock to real UTC: the shared fixture's login failure cleanup worker runs on
        // the real clock and would delete counters that already look expired.
        var clock = new MutableDateTimeProvider(RealUtcNow());
        using WebApplicationFactory<Program> testFactory = CreateFactory(clock);
        using HttpClient client = CreateClient(testFactory);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage failed = await LoginAsync(
                client, username, "WrongPassword1!", null, "192.0.2.10");
            failed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using HttpResponseMessage otherIp = await LoginAsync(
            client, username, IntegrationTestWebAppFactory.AdministratorPassword, null, "192.0.2.11");
        otherIp.StatusCode.ShouldBe(HttpStatusCode.OK, await otherIp.Content.ReadAsStringAsync());

        using HttpResponseMessage exhaustedOriginalIp = await LoginAsync(
            client, username, IntegrationTestWebAppFactory.AdministratorPassword, null, "192.0.2.10");
        exhaustedOriginalIp.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _ = await ReadGenericFailureAsync(exhaustedOriginalIp);

        using HttpResponseMessage otherUser = await LoginAsync(
            client, otherUsername, IntegrationTestWebAppFactory.AdministratorPassword, null, "192.0.2.10");
        otherUser.StatusCode.ShouldBe(HttpStatusCode.OK, await otherUser.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_ShouldRejectNfkcExpansionAndAcceptFullwidthCanonicalUsername()
    {
        string username = $"login-wide-{Guid.NewGuid():N}";
        await SeedUserAsync(username);
        var clock = new MutableDateTimeProvider(new DateTime(2026, 10, 28, 11, 0, 0, DateTimeKind.Utc));
        using WebApplicationFactory<Program> testFactory = CreateFactory(clock);
        using HttpClient client = CreateClient(testFactory);

        string expanded = new('\uFB03', 34);
        using HttpResponseMessage rejected = await LoginAsync(
            client, expanded, IntegrationTestWebAppFactory.AdministratorPassword, null, "192.0.2.12");
        rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        string fullwidth = string.Concat(username.Select(character => character is >= '!' and <= '~'
            ? (char)(character + 0xFEE0)
            : character));
        using HttpResponseMessage accepted = await LoginAsync(
            client, fullwidth, IntegrationTestWebAppFactory.AdministratorPassword, null, "192.0.2.12");
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cleanup_ShouldDeleteExpiredRowsButSkipActiveOrLockedPairsAndPreserveRenewal()
    {
        // Keep this deterministic test window earlier than any counters left by unrelated API cases
        // sharing the fixture database, so the worker's bounded batch contains only these rows.
        var clock = new MutableDateTimeProvider(new DateTime(2000, 10, 28, 12, 0, 0, DateTimeKind.Utc));
        using WebApplicationFactory<Program> testFactory = CreateFactory(clock);
        string expiredKey = LoginFailurePairKey.Create("cleanup-expired", "192.0.2.20").Value;
        string renewedKey = LoginFailurePairKey.Create("cleanup-renewed", "192.0.2.21").Value;
        string activeKey = LoginFailurePairKey.Create("cleanup-active", "192.0.2.22").Value;
        await SeedCounterAsync(testFactory, expiredKey, clock.UtcNow.AddMinutes(-16));
        await SeedCounterAsync(testFactory, renewedKey, clock.UtcNow.AddMinutes(-16));
        await SeedCounterAsync(testFactory, activeKey, clock.UtcNow);

        using LoginFailureCleanupWorker worker = new(
            testFactory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new LoginFailureProtectionOptions()),
            NullLogger<LoginFailureCleanupWorker>.Instance);

        await using (AsyncServiceScope holderScope = testFactory.Services.CreateAsyncScope())
        {
            ApplicationDbContext holderContext = holderScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            IApplicationLock applicationLock = holderScope.ServiceProvider.GetRequiredService<IApplicationLock>();
            await using IDbContextTransaction transaction = await holderContext.Database.BeginTransactionAsync();
            await applicationLock.AcquireAsync($"security:login-failure:{renewedKey}", CancellationToken.None);

            LoginFailureCounter renewed = await holderContext.LoginFailureCounters.SingleAsync(
                counter => counter.PairKey == renewedKey);
            renewed.RecordFailure(clock.UtcNow, TimeSpan.FromMinutes(15));
            await holderContext.SaveChangesAsync();

            // The expired key list contains this pair, but the worker cannot acquire its pair lock.
            // It skips it; the renewed expiry is then committed by the request-side transaction.
            (await worker.RunOnceAsync(10)).ShouldBe(1);
            await transaction.CommitAsync();
        }

        await using AsyncServiceScope verifyScope = testFactory.Services.CreateAsyncScope();
        ApplicationDbContext verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyContext.LoginFailureCounters.AnyAsync(counter => counter.PairKey == expiredKey)).ShouldBeFalse();
        LoginFailureCounter survivingRenewed = await verifyContext.LoginFailureCounters.SingleAsync(
            counter => counter.PairKey == renewedKey);
        survivingRenewed.ExpiresAtUtc.ShouldBeGreaterThan(clock.UtcNow);
        (await verifyContext.LoginFailureCounters.AnyAsync(counter => counter.PairKey == activeKey)).ShouldBeTrue();
        (await worker.RunOnceAsync(10)).ShouldBe(0);
    }

    private async Task SeedUserAsync(string username)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var user = User.Create(
            Guid.NewGuid(), $"{username}@example.test", username, "Login", "Window",
            hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        context.Users.Add(user);
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), user.Id, WellKnownRoles.AdministratorId, ScopeType.Enterprise, null));
        await context.SaveChangesAsync();
    }

    private static async Task SeedCounterAsync(WebApplicationFactory<Program> testFactory, string pairKey, DateTime startedAt)
    {
        await using AsyncServiceScope scope = testFactory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.LoginFailureCounters.Add(LoginFailureCounter.Start(pairKey, startedAt, TimeSpan.FromMinutes(15)));
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Returns the current UTC time truncated to whole seconds. The shared integration fixture runs
    /// the login failure cleanup worker on the real clock, and that worker deletes every counter
    /// whose expiry has already passed. Tests that need a counter row to survive therefore anchor
    /// their clock to the current real time instead of a fixed past stamp.
    /// </summary>
    private static DateTime RealUtcNow()
    {
        DateTime nowUtc = DateTime.UtcNow;
        return new DateTime(nowUtc.Ticks - nowUtc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private WebApplicationFactory<Program> CreateFactory(MutableDateTimeProvider clock) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDateTimeProvider>();
            services.AddSingleton<IDateTimeProvider>(clock);
            services.AddTransient<IStartupFilter, TestRemoteIpStartupFilter>();
        }));

    private static HttpClient CreateClient(WebApplicationFactory<Program> testFactory)
    {
        HttpClient client = testFactory.CreateClient();
        client.BaseAddress = new Uri("http://localhost/api/v1/");
        return client;
    }

    private static async Task<HttpResponseMessage> LoginAsync(
        HttpClient client,
        string username,
        string password,
        string? spoofedForwardedFor,
        string? trustedRemoteIp = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "auth/login")
        {
            Content = JsonContent.Create(new { username, password })
        };
        if (spoofedForwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", spoofedForwardedFor).ShouldBeTrue();
        }
        if (trustedRemoteIp is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", trustedRemoteIp).ShouldBeTrue();
        }

        return await client.SendAsync(request);
    }

    private static async Task<GenericFailure> ReadGenericFailureAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("success").GetBoolean().ShouldBeFalse();
        JsonElement error = body.RootElement.GetProperty("error");
        string code = error.GetProperty("code").GetString()!;
        string message = error.GetProperty("message").GetString()!;
        string details = error.GetProperty("details").ToString();
        code.ShouldBe("USERS_NOT_FOUND");
        message.ShouldBe("The user with the specified username was not found");
        return new GenericFailure(code, message, details);
    }

    private sealed record GenericFailure(string Code, string Message, string Details);

    private sealed class TestRemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => application =>
        {
            application.Use(async (context, nextRequest) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote-IP"], out IPAddress? remoteIp))
                {
                    context.Connection.RemoteIpAddress = remoteIp;
                }

                await nextRequest();
            });
            next(application);
        };
    }

    private sealed class MutableDateTimeProvider(DateTime utcNow) : IDateTimeProvider
    {
        public DateTime UtcNow { get; private set; } = utcNow;

        public void Advance(TimeSpan duration) => UtcNow = UtcNow.Add(duration);
    }
}
