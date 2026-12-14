using System.Security.Claims;
using System.Text;
using Application.Abstractions.Assets;
using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Ledger;
using Application.Abstractions.Materials;
using Application.Abstractions.Numbering;
using Application.Abstractions.Policies;
using Application.Abstractions.PolymorphicReferences;
using Application.Abstractions.Posting;
using Application.Abstractions.Recipients;
using Application.Abstractions.Storage;
using Application.Abstractions.Warehouses;
using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.Repair;
using Application.Users.Login;
using Application.Warehouses;
using Application.WarehouseDocuments.Create;
using Infrastructure.Assets;
using Infrastructure.AuditLogs;
using Infrastructure.Authentication;
using Infrastructure.Authorization;
using Infrastructure.Database;
using Infrastructure.DomainEvents;
using Infrastructure.DocumentLifecycleEvents;
using Infrastructure.InventoryCounts;
using Infrastructure.Idempotency;
using Infrastructure.Ledger;
using Infrastructure.Ledger.Reconciliation;
using Infrastructure.Ledger.Repair;
using Infrastructure.Materials;
using Infrastructure.Numbering;
using Infrastructure.OrganizationalUnits;
using Infrastructure.Policies;
using Infrastructure.PolymorphicReferences;
using Infrastructure.Recipients;
using Infrastructure.Storage;
using Infrastructure.Time;
using Infrastructure.WarehouseDocuments;
using Infrastructure.Warehouses;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SharedKernel;

namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration) =>
        services
            .AddServices(configuration)
            .AddDatabase(configuration)
            .AddHealthChecks(configuration)
            .AddAuthenticationInternal(configuration)
            .AddAuthorizationInternal();

    private static IServiceCollection AddServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<WarehouseCapabilityMigrationOptions>(
            configuration.GetSection(WarehouseCapabilityMigrationOptions.SectionName));
        services.Configure<WarehouseDocumentIdempotencyOptions>(
            configuration.GetSection(WarehouseDocumentIdempotencyOptions.SectionName));
        services.AddHostedService<WarehouseCapabilityMigrationPreflight>();

        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();

        services.AddSingleton<IAdministratorRecoveryAuthorizer, AdministratorRecoveryAuthorizer>();

        services.AddScoped<IAuditOperationContextAccessor, AuditOperationContextAccessor>();

        services.AddScoped<IRequestAuditContext, RequestAuditContext>();
        services.AddScoped<ICatalogWriteDenialAuditWriter, CatalogWriteDenialAuditWriter>();

        services.AddSingleton<AuditEntityRegistry>();

        services.AddSingleton<IAuditValuePolicy, AuditValuePolicy>();

        services.AddSingleton<IAuditRedactionService, AuditRedactionService>();

        services.AddTransient<IDomainEventsDispatcher, DomainEventsDispatcher>();

        services.AddSingleton<IDatabaseExceptionClassifier, PostgresDatabaseExceptionClassifier>();

        services.AddScoped<IReferenceNumberGenerator, ReferenceNumberGenerator>();

        services.AddScoped<ICapabilityCheckService, CapabilityCheckService>();

        services.AddScoped<IApplicationTransaction, EfApplicationTransaction>();
        services.AddScoped<IReadOnlySnapshotTransaction, EfReadOnlySnapshotTransaction>();

        services.AddScoped<PostgresApplicationLock>();
        services.AddScoped<IApplicationLock>(serviceProvider =>
            serviceProvider.GetRequiredService<PostgresApplicationLock>());

        services.AddScoped<IIdempotencyService, IdempotencyService>();

        services.AddHostedService<IdempotencyCleanupWorker>();

        services.AddOptions<LoginFailureProtectionOptions>()
            .Bind(configuration.GetSection(LoginFailureProtectionOptions.SectionName))
            .Validate(options => options.MaximumFailures is > 0 and <= 100,
                "Authentication:LoginFailureProtection:MaximumFailures must be between 1 and 100.")
            .Validate(options => options.WindowMinutes is > 0 and <= 1440,
                "Authentication:LoginFailureProtection:WindowMinutes must be between 1 and 1440.")
            .Validate(options => options.CleanupInitialDelay > TimeSpan.Zero,
                "Authentication:LoginFailureProtection:CleanupInitialDelay must be greater than zero.")
            .Validate(options => options.CleanupInterval > TimeSpan.Zero,
                "Authentication:LoginFailureProtection:CleanupInterval must be greater than zero.")
            .Validate(options => options.CleanupBatchSize is > 0 and <= 10_000,
                "Authentication:LoginFailureProtection:CleanupBatchSize must be between 1 and 10000.")
            .ValidateOnStart();
        services.AddHostedService<LoginFailureCleanupWorker>();

        services.AddScoped<IOrganizationalUnitRowLock, PostgresOrganizationalUnitRowLock>();

        services.AddScoped<IDocumentLock, ApplicationDocumentLock>();

        services.AddScoped<IInventoryLedgerWriter, InventoryLedgerWriter>();

        services.AddScoped<IInventoryBalanceRebuilder, InventoryBalanceRebuilder>();

        services.AddScoped<IInventoryBalanceReconciler, InventoryBalanceReconciler>();
        services.AddScoped<IInventoryBalanceMismatchPageReader, InventoryBalanceMismatchPageReader>();
        services.AddScoped<IInventoryBalanceRepairer, InventoryBalanceRepairer>();

        services.AddScoped<IInventoryKeyLock, PostgresInventoryKeyLock>();

        services.AddScoped<IDocumentPostingCoordinator, DocumentPostingCoordinator>();

        services.AddScoped<IDocumentPostingScopeResolver, DocumentPostingScopeResolver>();

        services.AddScoped<IActivePartyLookup, ActivePartyLookup>();

        services.AddScoped<ICounterpartResolver, CounterpartResolver>();

        services.AddScoped<IReversalPostingStrategy, ReversalPostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, ReceivingPostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, OpeningPostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, IssuePostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, TransferPostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, ReturnPostingStrategy>();

        services.AddScoped<IDocumentPostingStrategy, AdjustmentPostingStrategy>();

        services.AddScoped<IDocumentReversalSideEffectStrategy, AssetCustodyReversalSideEffectStrategy>();

        services.AddScoped<IDocumentReversalSideEffectStrategy, AdjustmentReversalSideEffectStrategy>();

        services.AddScoped<IDocumentReversalSideEffectStrategy, OpeningReversalGuardSideEffectStrategy>();

        services.AddScoped<IDocumentReversalSideEffectStrategy, ReceivingReversalGuardSideEffectStrategy>();

        services.AddScoped<IDocumentReversalSideEffectStrategy, TransferReversalGuardSideEffectStrategy>();

        services.AddSingleton<IAssetNumberGenerator, AssetNumberGenerator>();

        services.AddScoped<IReceivedAssetFactory, ReceivedAssetFactory>();

        services.AddScoped<IAssetUsageChecker, AssetUsageChecker>();

        services.AddScoped<IAssetKeyLock, PostgresAssetKeyLock>();

        services.AddScoped<IAssetLifecycleGuard, AssetLifecycleGuard>();

        services.AddScoped<IWarehouseOperationLock, PostgresWarehouseOperationLock>();

        services.AddScoped<IMaterialOperationLock, PostgresMaterialOperationLock>();

        services.AddScoped<IInventoryFreezePolicyService, InventoryFreezePolicyService>();

        services.AddScoped<ITransferPolicyService, TransferPolicyService>();

        services.AddScoped<IPolymorphicReferenceAuditor, PolymorphicReferenceAuditor>();

        services.AddHostedService<PolymorphicReferenceAuditWorker>();

        services.AddHostedService<InventoryBalanceVerificationWorker>();

        services.AddScoped<AssetPostingSelectionService>();

        services.AddScoped<IFileStorage, LocalFileStorage>();
        services.AddScoped<IAttachmentMalwareScanner, ClamAvAttachmentMalwareScanner>();
        services.AddHostedService<AttachmentMalwareScanStartupDiagnostics>();

        services.AddSingleton<IValidateOptions<LocalFileStorageOptions>, LocalFileStorageOptionsValidator>();

        services.AddScoped<IAttachmentFileCleanup, AttachmentFileCleanup>();

        services.AddHostedService<FileCleanupWorker>();

        services.AddOptions<LocalFileStorageOptions>()
            .Bind(configuration.GetSection(LocalFileStorageOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.RootPath),
                "AttachmentStorage:Local:RootPath is required.")
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<AttachmentMalwareScanOptions>, AttachmentMalwareScanOptionsValidator>();
        services.AddOptions<AttachmentMalwareScanOptions>()
            .Bind(configuration.GetSection(AttachmentMalwareScanOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<ClamAvAttachmentMalwareScanOptions>()
            .Bind(configuration.GetSection("AttachmentStorage:MalwareScan:ClamAv"))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ClamAvAttachmentMalwareScanOptions>, ClamAvAttachmentMalwareScanOptionsValidator>();

        services.AddOptions<AssetCreationOptions>()
            .Bind(configuration.GetSection(AssetCreationOptions.SectionName))
            .Validate(options => options.MaxAssetsPerLine is > 0 and <= 100_000,
                "AssetCreation:MaxAssetsPerLine must be between 1 and 100000.")
            .Validate(options =>
                    options.MaxAssetsPerDocument >= options.MaxAssetsPerLine &&
                    options.MaxAssetsPerDocument <= 1_000_000,
                "AssetCreation:MaxAssetsPerDocument must be at least MaxAssetsPerLine and no more than 1000000.")
            .Validate(options => options.MaxLinesPerDocument is > 0 and <= 10_000,
                "AssetCreation:MaxLinesPerDocument must be between 1 and 10000.")
            .ValidateOnStart();

        services.AddOptions<AttachmentStorageOptions>()
            .Bind(configuration.GetSection(AttachmentStorageOptions.SectionName))
            .Validate(options => options.MaxFileSizeInBytes > 0,
                "AttachmentStorage:MaxFileSizeInBytes must be greater than 0.")
            .Validate(options => options.AllowedMimeTypes.Length > 0,
                "AttachmentStorage:AllowedMimeTypes must not be empty.")
            .ValidateOnStart();

        services.AddOptions<FileCleanupOptions>()
            .Bind(configuration.GetSection(FileCleanupOptions.SectionName))
            .Validate(options => options.PollInterval > TimeSpan.Zero,
                "AttachmentStorage:Cleanup:PollInterval must be greater than zero.")
            .Validate(options => options.BatchSize is > 0 and <= 1_000,
                "AttachmentStorage:Cleanup:BatchSize must be between 1 and 1000.")
            .Validate(options => options.MaxRetryDelay > TimeSpan.Zero,
                "AttachmentStorage:Cleanup:MaxRetryDelay must be greater than zero.")
            .ValidateOnStart();

        services.AddOptions<NumberingOptions>()
            .Bind(configuration.GetSection(NumberingOptions.SectionName))
            .Validate(options => options.SequencePadding is > 0 and <= 12,
                "Numbering:SequencePadding must be between 1 and 12.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Separator),
                "Numbering:Separator is required.")
            .Validate(options => options.MaxReferenceNumberLength is > 0 and <= 100,
                "Numbering:MaxReferenceNumberLength must be between 1 and 100.")
            .Validate(options => options.DocumentTypeCodes().All(code =>
                    !string.IsNullOrWhiteSpace(code) &&
                    !code.Contains(options.Separator, StringComparison.Ordinal)),
                "Document type codes are required and must not contain Numbering:Separator.")
            .Validate(options => options.DocumentTypeCodes()
                    .Distinct(StringComparer.Ordinal)
                    .Count() == Enum.GetValues<Domain.Common.DocumentType>().Length,
                "Document type codes must be unique.")
            .ValidateOnStart();

        services.AddOptions<TransferPolicyOptions>()
            .Bind(configuration.GetSection(TransferPolicyOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<InventoryPolicyOptions>()
            .Bind(configuration.GetSection(InventoryPolicyOptions.SectionName))
            .Validate(
                options => string.Equals(
                    options.NegativeStockPolicy,
                    InventoryPolicyOptions.Block,
                    StringComparison.Ordinal),
                "Policies:Inventory:NegativeStockPolicy must be 'Block'.")
            .ValidateOnStart();

        services.AddOptions<PolymorphicReferenceAuditOptions>()
            .Bind(configuration.GetSection(PolymorphicReferenceAuditOptions.SectionName))
            .Validate(options => options.InitialDelay >= TimeSpan.Zero,
                "PolymorphicReferenceAudit:InitialDelay must not be negative.")
            .Validate(options => options.Interval > TimeSpan.Zero,
                "PolymorphicReferenceAudit:Interval must be greater than zero.")
            .Validate(options => options.MaximumLoggedFindingsPerCycle is > 0 and <= 10_000,
                "PolymorphicReferenceAudit:MaximumLoggedFindingsPerCycle must be between 1 and 10000.")
            .ValidateOnStart();

        services.AddOptions<InventoryBalanceVerificationOptions>()
            .Bind(configuration.GetSection(InventoryBalanceVerificationOptions.SectionName))
            .Validate(options => options.InitialDelay >= TimeSpan.Zero,
                "InventoryBalanceVerification:InitialDelay must not be negative.")
            .Validate(options => options.Interval > TimeSpan.Zero,
                "InventoryBalanceVerification:Interval must be greater than zero.")
            .Validate(options => options.MaximumLoggedFindingsPerCycle is > 0 and <= 10_000,
                "InventoryBalanceVerification:MaximumLoggedFindingsPerCycle must be between 1 and 10000.")
            .Validate(options => options.WarehouseBatchSize is > 0 and <= 500,
                "InventoryBalanceVerification:WarehouseBatchSize must be between 1 and 500.")
            .Validate(options => options.AdvisoryLockKey != 0,
                "InventoryBalanceVerification:AdvisoryLockKey must not be zero.")
            .ValidateOnStart();

        services.AddOptions<BootstrapAdministratorOptions>()
            .Bind(configuration.GetSection(BootstrapAdministratorOptions.SectionName))
            .Validate(
                BootstrapAdministratorOptions.IsValid,
                "BootstrapAdministrator configuration is invalid. Enabled bootstrap requires a valid ASCII email, normalized username, names, and a strong password.")
            .ValidateOnStart();

        services.AddOptions<IdempotencyCleanupOptions>()
            .Bind(configuration.GetSection(IdempotencyCleanupOptions.SectionName))
            .Validate(options => options.InitialDelay >= TimeSpan.Zero,
                "Idempotency:Cleanup:InitialDelay must not be negative.")
            .Validate(options => options.Interval > TimeSpan.Zero,
                "Idempotency:Cleanup:Interval must be greater than zero.")
            .Validate(options => options.BatchSize is > 0 and <= 10_000,
                "Idempotency:Cleanup:BatchSize must be between 1 and 10000.")
            .ValidateOnStart();

        services.AddOptions<AdministratorRecoveryOptions>()
            .Bind(configuration.GetSection(AdministratorRecoveryOptions.SectionName))
            .Validate(
                options => !options.Enabled ||
                           AdministratorRecoveryOptions.TryDecodeToken(options.Token, out _),
                $"AdministratorRecovery:Token must be Base64 for exactly {AdministratorRecoveryOptions.TokenBytes} random bytes when recovery is enabled.")
            .Validate(
                options => !options.Enabled ||
                           options.ExpiresAtUtc.Offset == TimeSpan.Zero,
                "AdministratorRecovery:ExpiresAtUtc must be an explicit UTC timestamp when recovery is enabled.")
            .Validate(
                options => !options.Enabled || options.ExpiresAtUtc > DateTime.UtcNow,
                "AdministratorRecovery:ExpiresAtUtc must be in the future when recovery is enabled.")
            .ValidateOnStart();

#pragma warning disable EXTEXP0018 // HybridCache is released; the API is stable in .NET 10.
        services.AddHybridCache();
#pragma warning restore EXTEXP0018

        return services;
    }

    private static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        string connectionString = configuration.GetConnectionString("Database")
            ?? string.Empty;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection string is not configured. " +
                "Set 'ConnectionStrings:Database' in appsettings.json or user secrets.");
        }
        DatabaseConnectionOptions databaseOptions = configuration
            .GetSection(DatabaseConnectionOptions.SectionName)
            .Get<DatabaseConnectionOptions>() ?? new DatabaseConnectionOptions();
        var databaseOptionsValidator = new DatabaseConnectionOptionsValidator();
        ValidateOptionsResult validationResult = databaseOptionsValidator.Validate(null, databaseOptions);
        if (validationResult.Failed)
        {
            throw new OptionsValidationException(
                DatabaseConnectionOptions.SectionName,
                typeof(DatabaseConnectionOptions),
                validationResult.Failures);
        }

        DatabaseEndpointClassifier.ValidateExpectedMode(connectionString, databaseOptions.EndpointMode);

        DatabaseTopologyConfiguration.Validate(configuration);

        var connectionStringBuilder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = databaseOptions.Pooling,
            MaxPoolSize = databaseOptions.MaxPoolSize,
            MinPoolSize = databaseOptions.MinPoolSize,
            Timeout = databaseOptions.ConnectionTimeoutSeconds,
            CommandTimeout = databaseOptions.CommandTimeoutSeconds,
            KeepAlive = databaseOptions.KeepAliveSeconds,
            CancellationTimeout = databaseOptions.CancellationTimeoutSeconds
        };
        PostgresStartupOptions.ApplyTimeouts(connectionStringBuilder, databaseOptions);

        services.AddScoped<AuditableEntityInterceptor>();

        services.AddScoped<AuditSaveChangesInterceptor>();

        services.AddScoped<DocumentLifecycleSaveChangesInterceptor>();

        services.AddSingleton(databaseOptions);

        services.AddHostedService(sp => new DatabaseConnectionStartupDiagnostics(
            databaseOptions,
            connectionString,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DatabaseConnectionStartupDiagnostics>>()));

        services.AddDbContext<ApplicationDbContext>(
            (sp, options) => options
                .UseNpgsql(connectionStringBuilder.ConnectionString, npgsqlOptions =>
                    npgsqlOptions
                        .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                        .CommandTimeout(databaseOptions.CommandTimeoutSeconds))
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(
                    sp.GetRequiredService<AuditableEntityInterceptor>(),
                    sp.GetRequiredService<DocumentLifecycleSaveChangesInterceptor>(),
                    sp.GetRequiredService<AuditSaveChangesInterceptor>())
                .AddInterceptors(sp.GetServices<DbCommandInterceptor>()));

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

        return services;
    }

    private static IServiceCollection AddHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        string connectionString = configuration.GetConnectionString("Database")!;
        DatabaseConnectionOptions databaseOptions = configuration
            .GetSection(DatabaseConnectionOptions.SectionName)
            .Get<DatabaseConnectionOptions>() ?? new DatabaseConnectionOptions();
        string readinessConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            // A health probe is short-lived and must not create another long-lived pool per process.
            Pooling = false,
            Timeout = databaseOptions.ConnectionTimeoutSeconds,
            CommandTimeout = databaseOptions.CommandTimeoutSeconds,
            CancellationTimeout = databaseOptions.CancellationTimeoutSeconds
        }.ConnectionString;

        services
            .AddHealthChecks()
            .AddCheck(
                "self",
                () => HealthCheckResult.Healthy(),
                tags: ["live"])
            .AddNpgSql(
                readinessConnectionString,
                name: "postgresql",
                tags: ["ready"]);

        return services;
    }

    private static IServiceCollection AddAuthenticationInternal(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var jwtOptions = JwtOptions.FromConfiguration(configuration);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.RequireHttpsMetadata = jwtOptions.RequireHttpsMetadata;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeyResolver = (_, _, keyId, _) => jwtOptions
                        .GetValidationSecrets(keyId)
                        .Select(secret => new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret))
                        {
                            KeyId = keyId
                        }),
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.Zero
                };
                o.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        string? subject = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ??
                                          context.Principal?.FindFirstValue("sub");

                        if (!Guid.TryParse(subject, out Guid userId) || userId == Guid.Empty)
                        {
                            context.Fail("The access token subject is missing or invalid.");
                        }

                        return Task.CompletedTask;
                    }
                };
            });

        services.AddSingleton(jwtOptions);
        services.AddHttpContextAccessor();
        services.AddScoped<IUserContext, UserContext>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<ITokenProvider, TokenProvider>();

        return services;
    }

    private static IServiceCollection AddAuthorizationInternal(this IServiceCollection services)
    {
        services.AddAuthorization();

        services.AddScoped<AuthorizationVersionProvider>();

        services.AddSingleton<AuthorizationCacheCoalescingTracker>();

        services.AddScoped<ScopeAuthorizationService>();
        services.AddScoped<IScopeAuthorizationService>(provider => provider.GetRequiredService<ScopeAuthorizationService>());
        services.AddScoped<IEffectivePermissionService>(provider => provider.GetRequiredService<ScopeAuthorizationService>());

        // Role administration resolves submitted permission codes against the marker-selected
        // catalog, so grant validation stays consistent with how effective permissions are computed.
        services.AddScoped<IActivePermissionCatalog, DbActivePermissionCatalog>();

        services.AddHostedService<BootstrapAdministratorSeeder>();
        services.AddHostedService<AuthorizationPolicyStartupValidator>();

        services.AddTransient<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddTransient<IAuthorizationHandler, AnyPermissionAuthorizationHandler>();

        services.AddSingleton<IAuthorizationMiddlewareResultHandler>(serviceProvider =>
            new CatalogWriteAuthorizationMiddlewareResultHandler(
                serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                new AuthorizationMiddlewareResultHandler(),
                serviceProvider.GetRequiredService<ILogger<CatalogWriteAuthorizationMiddlewareResultHandler>>()));

        services.AddTransient<IAuthorizationPolicyProvider, PermissionAuthorizationPolicyProvider>();

        return services;
    }
}
