namespace Infrastructure.Authorization;

internal interface ICatalogWriteDenialAuditWriter
{
    Task WriteAsync(Guid userId, string permission, CancellationToken cancellationToken);
}
