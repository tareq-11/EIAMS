using System.Text.Json;
using Application.Abstractions.Audit;
using Domain.AuditLogs;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.Authorization;

internal sealed class CatalogWriteDenialAuditWriter(
    ApplicationDbContext context,
    IRequestAuditContext requestAuditContext,
    IDateTimeProvider dateTimeProvider) : ICatalogWriteDenialAuditWriter
{
    private const string AuditEventName = "catalog.write.authorization_denied";
    private const string CommandName = "CatalogWriteAuthorization";

    public async Task WriteAsync(Guid userId, string permission, CancellationToken cancellationToken)
    {
        string summary = JsonSerializer.Serialize(new
        {
            @event = AuditEventName,
            permission,
            decision = "forbidden"
        });

        Result<AuditLog> auditResult = AuditLog.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            requestAuditContext.GetRequestId(),
            userId,
            "User",
            userId,
            aggregateType: null,
            aggregateId: null,
            action: AuditActions.AccessDenied,
            commandName: CommandName,
            summary: summary,
            ipAddress: null,
            createdAtUtc: dateTimeProvider.UtcNow);

        if (auditResult.IsFailure)
        {
            throw new InvalidOperationException("Catalog write denial audit record failed validation.");
        }

        context.AuditLogs.Add(auditResult.Value);
        await context.SaveChangesAsync(cancellationToken);
    }
}
