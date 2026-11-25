using System.Security.Claims;
using Application.Abstractions.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Authorization;

internal sealed class CatalogWriteAuthorizationMiddlewareResultHandler(
    IServiceScopeFactory scopeFactory,
    IAuthorizationMiddlewareResultHandler innerHandler,
    ILogger<CatalogWriteAuthorizationMiddlewareResultHandler> logger)
    : IAuthorizationMiddlewareResultHandler
{
    internal static readonly EventId AuditPersistenceFailedEvent =
        new(5301, "CatalogWriteDenialAuditPersistenceFailed");

    private static readonly object AuditedDenialItemKey = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        bool auditPersistenceFailed = false;
        if (TryGetCatalogWriteDenial(context, authorizeResult, out Guid userId) &&
            !context.Items.ContainsKey(AuditedDenialItemKey))
        {
            // Mark before attempting persistence so failures or re-entry cannot duplicate this request's audit.
            context.Items[AuditedDenialItemKey] = true;

            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                ICatalogWriteDenialAuditWriter auditWriter =
                    scope.ServiceProvider.GetRequiredService<ICatalogWriteDenialAuditWriter>();
                await auditWriter.WriteAsync(userId, PermissionCodes.Catalog.Manage, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // Client disconnect/request cancellation is not an operational audit failure.
            }
            catch
            {
                auditPersistenceFailed = true;
            }
        }

        if (auditPersistenceFailed)
        {
            TryLogAuditPersistenceFailure();
        }

        await innerHandler.HandleAsync(next, context, policy, authorizeResult);
    }

    private void TryLogAuditPersistenceFailure()
    {
        try
        {
            logger.LogError(
                AuditPersistenceFailedEvent,
                "Catalog write denial audit persistence failed; authorization remains denied.");
        }
        catch
        {
            // Logging must not change the authorization result either.
        }
    }

    private static bool TryGetCatalogWriteDenial(
        HttpContext context,
        PolicyAuthorizationResult authorizeResult,
        out Guid userId)
    {
        userId = Guid.Empty;
        if (!authorizeResult.Forbidden || context.User.Identity?.IsAuthenticated != true ||
            authorizeResult.AuthorizationFailure?.FailedRequirements is not { } failedRequirements ||
            !failedRequirements.Any(IsCatalogWriteRequirement))
        {
            return false;
        }

        string? subject = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ??
                          context.User.FindFirstValue("sub");
        return Guid.TryParse(subject, out userId) && userId != Guid.Empty;
    }

    private static bool IsCatalogWriteRequirement(IAuthorizationRequirement requirement) =>
        requirement is PermissionRequirement permissionRequirement &&
        permissionRequirement.Permission == PermissionCodes.Catalog.Manage ||
        requirement is AnyPermissionRequirement anyPermissionRequirement &&
        anyPermissionRequirement.Permissions.Contains(PermissionCodes.Catalog.Manage, StringComparer.Ordinal);
}
