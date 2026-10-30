using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Application.Abstractions.Data;
using SharedKernel;

namespace Infrastructure.Authentication;

internal sealed class LoginFailureCleanupWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<Application.Users.Login.LoginFailureProtectionOptions> options,
    ILogger<LoginFailureCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Application.Users.Login.LoginFailureProtectionOptions settings = options.Value;
        if (!settings.CleanupEnabled)
        {
            return;
        }

        try
        {
            await Task.Delay(settings.CleanupInitialDelay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.CleanupInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int deleted = await RunOnceAsync(settings.CleanupBatchSize, stoppingToken);
                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {CounterCount} expired login failure counters", deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to clean expired login failure counters; the bounded cycle will be retried later");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal async Task<int> RunOnceAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 10_000);

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IApplicationLock applicationLock = scope.ServiceProvider.GetRequiredService<IApplicationLock>();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime nowUtc = clock.UtcNow;

        string[] expiredPairKeys = await context.LoginFailureCounters
            .AsNoTracking()
            .Where(counter => counter.ExpiresAtUtc <= nowUtc)
            .OrderBy(counter => counter.ExpiresAtUtc)
            .ThenBy(counter => counter.PairKey)
            .Select(counter => counter.PairKey)
            .Take(batchSize)
            .ToArrayAsync(cancellationToken);

        int deleted = 0;
        foreach (string pairKey in expiredPairKeys)
        {
            await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            bool acquired = await applicationLock.TryAcquireAsync(
                $"security:login-failure:{pairKey}", cancellationToken);
            if (!acquired)
            {
                continue;
            }

            deleted += await context.LoginFailureCounters
                .Where(counter => counter.PairKey == pairKey && counter.ExpiresAtUtc <= nowUtc)
                .ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return deleted;
    }
}
