using Application.Abstractions.Data;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.AuditLogs;
using Domain.Custodies;
using Domain.CustodyHistories;
using Domain.DocumentAttachments;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.DocumentLifecycleEvents;
using Domain.DocumentSequences;
using Domain.DurableCustodies;
using Domain.DurableCustodyAllocations;
using Domain.Employees;
using Domain.ExternalParties;
using Domain.InventoryAdjustments;
using Domain.InventoryBalances;
using Domain.InventoryCounts;
using Domain.Idempotency;
using Domain.IssueTos;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.MaterialUnitConversions;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Permissions;
using Domain.ReceivingInfos;
using Domain.ReturnInfos;
using Domain.Roles;
using Domain.Sites;
using Domain.StockMovements;
using Domain.TrackedMaterialUnits;
using Domain.TransferInfos;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using Infrastructure.DomainEvents;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace Infrastructure.Database;

public sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options,
    IDomainEventsDispatcher domainEventsDispatcher,
    HybridCache? hybridCache = null,
    ILogger<ApplicationDbContext>? logger = null)
    : DbContext(options), IApplicationDbContext
{
    private readonly HashSet<string> pendingCacheInvalidationTags = new(StringComparer.Ordinal);
    private readonly List<IDomainEvent> pendingDomainEvents = [];
    private long? pendingCacheInvalidationStartedTimestamp;

    public DbSet<User> Users { get; set; }

    public DbSet<LoginFailureCounter> LoginFailureCounters { get; set; }

    public DbSet<RefreshToken> RefreshTokens { get; set; }

    public DbSet<IdempotencyRecord> IdempotencyRecords { get; set; }

    public DbSet<Organization> Organizations { get; set; }

    public DbSet<Site> Sites { get; set; }

    public DbSet<OrganizationalUnit> OrganizationalUnits { get; set; }

    public DbSet<Employee> Employees { get; set; }

    public DbSet<ExternalParty> ExternalParties { get; set; }

    public DbSet<Role> Roles { get; set; }

    public DbSet<RoleAllowedScopeType> RoleAllowedScopeTypes { get; set; }

    public DbSet<Permission> Permissions { get; set; }

    public DbSet<PermissionAllowedScopeType> PermissionAllowedScopeTypes { get; set; }

    public DbSet<RolePermission> RolePermissions { get; set; }

    public DbSet<UserRoleScope> UserRoleScopes { get; set; }

    public DbSet<PermissionCodeMapping> PermissionCodeMappings { get; set; }

    public DbSet<AuthorizationPolicyVersion> AuthorizationPolicyVersions { get; set; }

    public DbSet<UnitOfMeasure> UnitsOfMeasure { get; set; }

    public DbSet<MaterialDomain> MaterialDomains { get; set; }

    public DbSet<MaterialCategory> MaterialCategories { get; set; }

    public DbSet<MaterialFamily> MaterialFamilies { get; set; }

    public DbSet<Material> Materials { get; set; }

    public DbSet<MaterialUnitConversion> MaterialUnitConversions { get; set; }

    public DbSet<Warehouse> Warehouses { get; set; }

    public DbSet<WarehouseCapability> WarehouseCapabilities { get; set; }

    public DbSet<WarehouseCapabilityOperation> WarehouseCapabilityOperations { get; set; }

    public DbSet<WarehouseMaterialSetting> WarehouseMaterialSettings { get; set; }

    public DbSet<DocumentSequence> DocumentSequences { get; set; }

    public DbSet<WarehouseDocument> WarehouseDocuments { get; set; }

    public DbSet<WarehouseInitializationState> WarehouseInitializationStates { get; set; }

    public DbSet<DocumentLine> DocumentLines { get; set; }

    public DbSet<DocumentLineAssetInput> DocumentLineAssetInputs { get; set; }

    public DbSet<DocumentLifecycleEvent> DocumentLifecycleEvents { get; set; }

    public DbSet<DocumentAttachment> DocumentAttachments { get; set; }

    public DbSet<StockMovement> StockMovements { get; set; }

    public DbSet<InventoryBalance> InventoryBalances { get; set; }

    public DbSet<Asset> Assets { get; set; }

    public DbSet<ReceivingInfo> ReceivingInfos { get; set; }

    public DbSet<IssueTo> IssueTos { get; set; }

    public DbSet<TransferInfo> TransferInfos { get; set; }

    public DbSet<AssetMovementHistory> AssetMovementHistories { get; set; }

    public DbSet<Custody> Custodies { get; set; }

    public DbSet<CustodyHistory> CustodyHistories { get; set; }

    public DbSet<TrackedMaterialUnit> TrackedMaterialUnits { get; set; }

    public DbSet<DurableCustodyAllocation> DurableCustodyAllocations { get; set; }

    public DbSet<DurableCustodyHistory> DurableCustodyHistories { get; set; }

    public DbSet<DocumentLineAssetSelection> DocumentLineAssetSelections { get; set; }

    public DbSet<ReturnInfo> ReturnInfos { get; set; }

    public DbSet<AssetCurrentStatusView> AssetCurrentStatuses { get; set; }

    public DbSet<InventoryCount> InventoryCounts { get; set; }

    public DbSet<InventoryCountScopeMaterial> InventoryCountScopeMaterials { get; set; }

    public DbSet<InventoryCountLine> InventoryCountLines { get; set; }

    public DbSet<InventoryAdjustment> InventoryAdjustments { get; set; }

    public DbSet<AdjustmentLine> AdjustmentLines { get; set; }

    public DbSet<AuditLog> AuditLogs { get; set; }

    public DbSet<AuditLogEntry> AuditLogEntries { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        modelBuilder.HasDefaultSchema(Schemas.Default);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Persist state first. With an explicit application transaction, domain-event handlers are
        // deferred until commit so external side effects cannot extend locks or roll back valid data.

        string[] invalidatedCacheTags = GetInvalidatedCacheTags();
        List<IDomainEvent> domainEvents = ExtractDomainEvents();
        int result = await base.SaveChangesAsync(cancellationToken);

        if (Database.CurrentTransaction is not null)
        {
            pendingCacheInvalidationTags.UnionWith(invalidatedCacheTags);
            pendingDomainEvents.AddRange(domainEvents);
            if (invalidatedCacheTags.Length > 0)
            {
                pendingCacheInvalidationStartedTimestamp ??= Stopwatch.GetTimestamp();
            }
        }
        else
        {
            await InvalidateCacheTagsWithMetricsAsync(
                invalidatedCacheTags,
                phase: "immediate",
                pendingStartedTimestamp: null,
                cancellationToken);
            await PublishDomainEventsAsync(domainEvents, cancellationToken);
        }

        return result;
    }

    internal async Task FlushPostCommitActionsAsync(CancellationToken cancellationToken)
    {
        await FlushCacheInvalidationAsync(cancellationToken);
        await FlushDomainEventsAsync(cancellationToken);
    }

    private async Task FlushCacheInvalidationAsync(CancellationToken cancellationToken)
    {
        string[] tags = pendingCacheInvalidationTags.ToArray();
        long? pendingStartedTimestamp = pendingCacheInvalidationStartedTimestamp;
        if (tags.Length == 0)
        {
            return;
        }

        const int maximumAttempts = 3;
        for (int attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                await InvalidateCacheTagsWithMetricsAsync(
                    tags,
                    phase: "post_commit",
                    pendingStartedTimestamp,
                    cancellationToken);
                pendingCacheInvalidationTags.ExceptWith(tags);
                pendingCacheInvalidationStartedTimestamp = null;
                return;
            }
            catch (Exception exception) when (attempt < maximumAttempts)
            {
                logger?.LogWarning(
                    exception,
                    "Post-commit cache invalidation attempt {Attempt} of {MaximumAttempts} failed",
                    attempt,
                    maximumAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), CancellationToken.None);
            }
            catch (Exception exception)
            {
                // The database transaction is already committed. Returning a 500 here would invite
                // clients to retry a write that actually succeeded. Keep this as a visible operational
                // failure; durable/multi-instance invalidation is handled as a separate deployment concern.
                logger?.LogCritical(
                    exception,
                    "Post-commit cache invalidation failed after {MaximumAttempts} attempts for {TagCount} tags",
                    maximumAttempts,
                    tags.Length);
                pendingCacheInvalidationTags.ExceptWith(tags);
                pendingCacheInvalidationStartedTimestamp = null;
                return;
            }
        }
    }

    private async Task FlushDomainEventsAsync(CancellationToken cancellationToken)
    {
        IDomainEvent[] domainEvents = pendingDomainEvents.ToArray();
        pendingDomainEvents.Clear();

        if (domainEvents.Length == 0)
        {
            return;
        }

        try
        {
            await PublishDomainEventsAsync(domainEvents, cancellationToken);
        }
        catch (Exception exception)
        {
            // The database transaction has committed. Propagating the exception would invite the
            // caller to retry a write that already succeeded. Side effects requiring guaranteed
            // delivery must use a durable outbox rather than an in-memory domain-event handler.
            logger?.LogCritical(
                exception,
                "Post-commit domain event dispatch failed for {DomainEventCount} events",
                domainEvents.Length);
        }
    }

    internal void DiscardPostCommitActions()
    {
        pendingCacheInvalidationTags.Clear();
        pendingCacheInvalidationStartedTimestamp = null;
        pendingDomainEvents.Clear();
    }

    private async Task InvalidateCacheTagsWithMetricsAsync(
        string[] tags,
        string phase,
        long? pendingStartedTimestamp,
        CancellationToken cancellationToken)
    {
        long startedTimestamp = Stopwatch.GetTimestamp();
        bool succeeded = false;

        try
        {
            await InvalidateCacheTagsAsync(tags, cancellationToken);
            succeeded = true;
        }
        finally
        {
            CacheInvalidationMetrics.Record(
                phase,
                tags.Length,
                startedTimestamp,
                succeeded,
                pendingStartedTimestamp);
        }
    }

    private async Task InvalidateCacheTagsAsync(
        string[] tags,
        CancellationToken cancellationToken)
    {
        HybridCache? cache = hybridCache;
        if (cache is null || tags.Length == 0)
        {
            return;
        }

        await Task.WhenAll(tags.Select(tag =>
            cache.RemoveByTagAsync(tag, cancellationToken).AsTask()));
    }

    private string[] GetInvalidatedCacheTags() => ChangeTracker.Entries()
        .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
        .Select(entry => entry.Entity switch
        {
            Organization => "organizations",
            Site => "sites",
            OrganizationalUnit => "organizational-units",
            Employee => "employees",
            ExternalParty => "external-parties",
            MaterialDomain => "domains",
            MaterialCategory => "categories",
            MaterialFamily => "families",
            Material => "materials",
            UnitOfMeasure => "uom",
            Warehouse => "warehouses",
            User or Role or RolePermission or UserRoleScope => "auth-roles",
            _ => null
        })
        .Where(tag => tag is not null)
        .Select(tag => tag!)
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private async Task PublishDomainEventsAsync(
        IEnumerable<IDomainEvent> domainEvents,
        CancellationToken cancellationToken)
    {
        await domainEventsDispatcher.DispatchAsync(domainEvents, cancellationToken);
    }

    private List<IDomainEvent> ExtractDomainEvents()
    {
        var domainEvents = ChangeTracker
            .Entries()
            .Select(entry => entry.Entity)
            .OfType<IDomainEventSource>()
            .SelectMany(source =>
            {
                List<IDomainEvent> domainEvents = source.DomainEvents;

                source.ClearDomainEvents();

                return domainEvents;
            })
            .ToList();
        return domainEvents;
    }
}
