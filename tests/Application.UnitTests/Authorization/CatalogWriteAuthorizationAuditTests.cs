using System.Security.Claims;
using Application.Abstractions.Authorization;
using Infrastructure.Authorization;
using Infrastructure.Database;
using Infrastructure.DomainEvents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Application.UnitTests.Authorization;

public sealed class CatalogWriteAuthorizationAuditTests
{
    [Fact]
    public async Task Handler_AuditsOnlyFinalAuthenticatedCatalogWriteForbid_AndPreservesForbidOnAuditFailure()
    {
        var userId = Guid.NewGuid();
        var writer = new TestAuditWriter((_, _, _) =>
            Task.FromException(new InvalidOperationException("simulated audit failure")));
        using ServiceProvider provider = CreateWriterProvider(writer);
        IAuthorizationMiddlewareResultHandler inner = CreateForbiddenResultHandler();
        CatalogWriteAuthorizationMiddlewareResultHandler handler = CreateHandler(
            provider.GetRequiredService<IServiceScopeFactory>(), inner);
        DefaultHttpContext httpContext = AuthenticatedContext(userId);
        AuthorizationPolicy policy = CreatePolicy(new PermissionRequirement(PermissionCodes.Catalog.Manage));
        var denied = PolicyAuthorizationResult.Forbid(
            AuthorizationFailure.Failed([new PermissionRequirement(PermissionCodes.Catalog.Manage)]));

        await handler.HandleAsync(_ => Task.CompletedTask, httpContext, policy, denied);
        await handler.HandleAsync(_ => Task.CompletedTask, httpContext, policy, denied);

        httpContext.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        writer.CallCount.ShouldBe(1);
        writer.LastUserId.ShouldBe(userId);
        writer.LastPermission.ShouldBe(PermissionCodes.Catalog.Manage);
        await inner.Received(2).HandleAsync(
            Arg.Any<RequestDelegate>(), httpContext, policy, denied);
    }

    [Fact]
    public async Task Handler_DoesNotAuditAnonymousChallengeNonCatalogForbidOrSuccessfulAlternatePolicy()
    {
        var userId = Guid.NewGuid();
        var writer = new TestAuditWriter((_, _, _) => Task.CompletedTask);
        using ServiceProvider provider = CreateWriterProvider(writer);
        IAuthorizationMiddlewareResultHandler inner = CreateForbiddenResultHandler();
        CatalogWriteAuthorizationMiddlewareResultHandler handler = CreateHandler(
            provider.GetRequiredService<IServiceScopeFactory>(), inner);
        AuthorizationPolicy catalogAlternativePolicy = CreatePolicy(
            new AnyPermissionRequirement([PermissionCodes.Catalog.Manage, PermissionCodes.Users.Manage]));

        await handler.HandleAsync(
            _ => Task.CompletedTask,
            AuthenticatedContext(userId),
            catalogAlternativePolicy,
            PolicyAuthorizationResult.Success());
        await handler.HandleAsync(
            _ => Task.CompletedTask,
            AuthenticatedContext(userId),
            CreatePolicy(new PermissionRequirement(PermissionCodes.Warehouses.View)),
            PolicyAuthorizationResult.Forbid(AuthorizationFailure.Failed(
                [new PermissionRequirement(PermissionCodes.Warehouses.View)])));
        await handler.HandleAsync(
            _ => Task.CompletedTask,
            new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) },
            CreatePolicy(new PermissionRequirement(PermissionCodes.Catalog.Manage)),
            PolicyAuthorizationResult.Challenge());

        writer.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task StartupValidator_EmitsStableCriticalEventAndRethrowsWhenDatabaseValidationFails()
    {
        using ServiceProvider provider = CreateUnreachableDatabaseProvider();
        var logger = new RecordingLogger<AuthorizationPolicyStartupValidator>();
        var validator = new AuthorizationPolicyStartupValidator(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new TestHostEnvironment("Production"),
            logger);

        Exception? failure = await Record.ExceptionAsync(() => validator.StartAsync(CancellationToken.None));

        failure.ShouldNotBeNull();
        failure.ShouldBeOfType<InvalidOperationException>();
        logger.Events.ShouldContain(entry =>
            entry.Level == LogLevel.Critical &&
            entry.EventId == AuthorizationPolicyStartupValidator.StartupValidationFailedEvent &&
            entry.Message.Contains("host startup remains blocked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartupValidator_DoesNotSignalExpectedCancellation()
    {
        using ServiceProvider provider = CreateUnreachableDatabaseProvider();
        var logger = new RecordingLogger<AuthorizationPolicyStartupValidator>();
        var validator = new AuthorizationPolicyStartupValidator(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new TestHostEnvironment("Production"),
            logger);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => validator.StartAsync(cancellation.Token));

        logger.Events.ShouldBeEmpty();
    }

    private static ServiceProvider CreateWriterProvider(ICatalogWriteDenialAuditWriter writer)
    {
        var services = new ServiceCollection();
        services.AddScoped<ICatalogWriteDenialAuditWriter>(_ => writer);
        return services.BuildServiceProvider();
    }

    private static ServiceProvider CreateUnreachableDatabaseProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IDomainEventsDispatcher>());
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(
            "Host=127.0.0.1;Port=1;Database=startup_signal_test;Username=test;Password=test;Timeout=1;Command Timeout=1;Pooling=false"));
        return services.BuildServiceProvider();
    }

    private static CatalogWriteAuthorizationMiddlewareResultHandler CreateHandler(
        IServiceScopeFactory scopeFactory,
        IAuthorizationMiddlewareResultHandler inner) =>
        new(scopeFactory, inner, NullLogger<CatalogWriteAuthorizationMiddlewareResultHandler>.Instance);

    private static IAuthorizationMiddlewareResultHandler CreateForbiddenResultHandler()
    {
        IAuthorizationMiddlewareResultHandler inner = Substitute.For<IAuthorizationMiddlewareResultHandler>();
        inner.HandleAsync(
                Arg.Any<RequestDelegate>(),
                Arg.Any<HttpContext>(),
                Arg.Any<AuthorizationPolicy>(),
                Arg.Any<PolicyAuthorizationResult>())
            .Returns(call =>
            {
                call.Arg<HttpContext>().Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            });
        return inner;
    }

    private static AuthorizationPolicy CreatePolicy(params IAuthorizationRequirement[] requirements) =>
        new AuthorizationPolicyBuilder().AddRequirements(requirements).Build();

    private static DefaultHttpContext AuthenticatedContext(Guid userId) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"))
    };

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "AuthorizationStartupTests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Events.Add((logLevel, eventId, formatter(state, exception)));
    }

    private sealed class TestAuditWriter(
        Func<Guid, string, CancellationToken, Task> write) : ICatalogWriteDenialAuditWriter
    {
        public int CallCount { get; private set; }
        public Guid LastUserId { get; private set; }
        public string? LastPermission { get; private set; }

        public Task WriteAsync(Guid userId, string permission, CancellationToken cancellationToken)
        {
            CallCount++;
            LastUserId = userId;
            LastPermission = permission;
            return write(userId, permission, cancellationToken);
        }
    }
}
