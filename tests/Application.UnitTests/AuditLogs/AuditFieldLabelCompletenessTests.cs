using System.Reflection;
using Infrastructure.AuditLogs;
using Infrastructure.Database;
using Infrastructure.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using SharedKernel;
using Shouldly;
using Xunit;

namespace Application.UnitTests.AuditLogs;

/// <summary>
/// Proves the audit field-label dictionary is COMPLETE for the audited surface.
/// <para>
/// The audit interceptor records the EF column name as an entry's field name
/// (<c>AuditSaveChangesInterceptor.CaptureEntry</c>), so every mapped column of every entity in
/// <see cref="AuditEntityRegistry"/> can reach the Arabic audit detail. A column with no label in
/// <c>AuditRedactionService.FieldLabels</c> falls back to the raw English column name, which is
/// what the user sees. These tests enumerate the audited columns straight from the EF model
/// (the same model the interceptor reads at runtime) and fail when one of them has no label.
/// </para>
/// </summary>
public sealed class AuditFieldLabelCompletenessTests
{
    /// <summary>
    /// The columns <see cref="AuditValuePolicy"/> keeps out of the audit trail on purpose:
    /// technical stamps and the entity key. They never become an audit entry field.
    /// </summary>
    private static readonly string[] DeliberateNoiseExclusions =
    [
        "id",
        "created_at_utc",
        "created_by",
        "updated_at_utc",
        "updated_by",
        "row_version"
    ];

    private readonly AuditRedactionService _service = new();

    [Fact]
    public void FieldLabels_Should_CoverEveryCapturedColumn_WhenAuditedEntitiesAreEnumerated()
    {
        // Arrange
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        List<AuditedColumn> columns = EnumerateAuditedColumns(context);

        // Anti-vacuity: an empty or tiny enumeration would make this guard pass for the wrong
        // reason. Today the audited surface is 44 entities / 274 captured columns.
        columns.Count.ShouldBeGreaterThan(200, "The audited surface enumeration collapsed.");
        columns.Select(column => column.EntityType).Distinct().Count()
            .ShouldBeGreaterThan(30, "The audited entity enumeration collapsed.");

        List<string> offenders = [];

        // Act
        foreach (AuditedColumn column in columns.Where(column => !column.IsExcluded))
        {
            string displayAr = _service.GetFieldDisplayAr(column.EntityType, column.Name);
            string displayEn = _service.GetFieldDisplayEn(column.EntityType, column.Name);

            if (displayAr == column.Name || displayEn == column.Name)
            {
                offenders.Add($"{column.EntityType}.{column.Name}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(displayAr) ||
                displayAr.Any(IsLatinLetter) ||
                !displayAr.Any(char.IsLetter))
            {
                offenders.Add($"{column.EntityType}.{column.Name} -> '{displayAr}'");
            }
        }

        // Assert
        offenders.ShouldBeEmpty(
            "Every column captured into an audit entry must have an Arabic field label; " +
            "a missing label renders the raw English column name in the Arabic audit detail.");
    }

    [Fact]
    public void FieldLabels_Should_NotContainLatinLettersOrEmptyArabic_ForEveryEntry()
    {
        // Arrange
        Dictionary<string, (string Ar, string En)> labels = ReadFieldLabels();

        // Act
        List<string> offenders = [];

        foreach ((string column, (string Ar, string En) label) in labels)
        {
            if (string.IsNullOrWhiteSpace(label.Ar) ||
                label.Ar.Any(IsLatinLetter) ||
                !label.Ar.Any(char.IsLetter))
            {
                offenders.Add($"{column} -> '{label.Ar}'");
            }

            if (string.IsNullOrWhiteSpace(label.En))
            {
                offenders.Add($"{column} -> empty English label");
            }
        }

        // Assert
        offenders.ShouldBeEmpty(
            "Every field label must carry a non-empty Arabic text with no Latin letters.");
    }

    [Fact]
    public void AuditedColumns_Should_BeExcludedOnlyForDocumentedNoiseOrCredentialMarkers()
    {
        // Arrange
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        List<AuditedColumn> columns = EnumerateAuditedColumns(context);

        // Act + Assert: nothing is excluded from the audit trail except the documented noise
        // columns and credential markers; every other audited column is captured and labelled.
        var unexpectedExclusions = columns
            .Where(column => column.IsExcluded)
            .Where(column => !DeliberateNoiseExclusions.Contains(column.Name, StringComparer.Ordinal) &&
                             !AuditSensitiveDataPolicy.IsSensitive(column.Name))
            .Select(column => $"{column.EntityType}.{column.Name}")
            .ToList();

        unexpectedExclusions.ShouldBeEmpty(
            "Only audit-noise columns and credential markers may stay out of the audit trail.");

        foreach (string noiseColumn in DeliberateNoiseExclusions)
        {
            new AuditValuePolicy()
                .IsExcludedField("WarehouseDocument", noiseColumn)
                .ShouldBeTrue(
                    $"{noiseColumn} is documented as excluded from capture but the policy no longer excludes it.");
        }

        new AuditValuePolicy()
            .IsExcludedField("WarehouseDocument", "document_type")
            .ShouldBeFalse(
                "document_type is captured, so it must not be treated as audit noise.");
    }

    /// <summary>
    /// Reads the private static label dictionary. The field lookup must use the Static flag and
    /// the exact field name: an earlier revision of a sibling guard read a non-existent field,
    /// the enumeration stayed empty and the guard passed vacuously. Do not "simplify" this.
    /// </summary>
    private static Dictionary<string, (string Ar, string En)> ReadFieldLabels()
    {
        FieldInfo field = typeof(AuditRedactionService).GetField(
            "FieldLabels",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "AuditRedactionService.FieldLabels was not found; the guard would pass vacuously.");

        object? raw = field.GetValue(null);

        return raw switch
        {
            Dictionary<string, (string Ar, string En)> typed => typed,
            _ => throw new InvalidOperationException(
                "AuditRedactionService.FieldLabels was not a label dictionary; the guard would pass vacuously.")
        };
    }

    /// <summary>
    /// Enumerates the columns of every audited entity, mirroring the interceptor's own filters:
    /// audited entity (<see cref="AuditEntityRegistry"/>), non-shadow property and a mapped
    /// column. A column is marked excluded when <see cref="AuditValuePolicy"/> drops it as
    /// audit noise or as a credential marker.
    /// </summary>
    private static List<AuditedColumn> EnumerateAuditedColumns(ApplicationDbContext context)
    {
        AuditEntityRegistry registry = new();
        AuditValuePolicy valuePolicy = new();
        List<AuditedColumn> columns = [];

        foreach (IEntityType entityType in context.Model.GetEntityTypes())
        {
            if (entityType.IsOwned() || entityType.GetTableName() is null)
            {
                continue;
            }

            if (!registry.TryGet(entityType.ClrType, out AuditEntityRegistry.Mapping? mapping))
            {
                continue;
            }

            StoreObjectIdentifier? table = StoreObjectIdentifier.Create(entityType, StoreObjectType.Table);

            if (table is null)
            {
                continue;
            }

            foreach (IProperty property in entityType.GetProperties())
            {
                if (property.IsShadowProperty())
                {
                    continue;
                }

                string? column = property.GetColumnName(table.Value);

                if (column is null)
                {
                    continue;
                }

                bool excluded =
                    valuePolicy.IsExcludedField(mapping.EntityType, column) ||
                    valuePolicy.IsForbidden(mapping.EntityType, column);

                columns.Add(new AuditedColumn(mapping.EntityType, column, excluded));
            }
        }

        return columns;
    }

    private static ApplicationDbContext BuildContextWithoutConnecting()
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();

        // Same provider and naming convention as the production registration in
        // DependencyInjection.AddInfrastructure, so the column names match the stored schema.
        optionsBuilder.UseNpgsql("Host=localhost;Database=dummy");
        optionsBuilder.UseSnakeCaseNamingConvention();

        return new ApplicationDbContext(optionsBuilder.Options, new NoOpDomainEventsDispatcher());
    }

    private static bool IsLatinLetter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private sealed record AuditedColumn(string EntityType, string Name, bool IsExcluded);

    private sealed class NoOpDomainEventsDispatcher : IDomainEventsDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
