using System.Reflection;
using Domain.AuditLogs;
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
/// Proves the audit ENTITY-TYPE label dictionary is COMPLETE for the audited surface.
/// <para>
/// The audit interceptor writes the canonical entity type name of every audited entity into
/// <c>AuditLog.EntityType</c> (<see cref="AuditEntityRegistry"/>), and the API returns that name
/// to the UI as the audit row's entity label. A name with no entry in
/// <c>AuditRedactionService.EntityTypeLabels</c> falls back to the raw English name, which is
/// what the user sees in the Arabic audit detail. These tests enumerate the audited entity types
/// straight from the EF model (the same model the interceptor reads at runtime) and fail when one
/// of them has no label, or when a label names an entity that is never audited.
/// </para>
/// </summary>
public sealed class AuditEntityTypeLabelCompletenessTests
{
    /// <summary>
    /// Entity type names that carry an Arabic label although the interceptor never captures them
    /// field by field. <c>DurableCustody</c> is the aggregate type of <c>DurableCustodyHistory</c>
    /// rows and a legal <c>AuditLog.EntityType</c> value (<c>KnownAuditEntityTypes</c>), but no EF
    /// entity maps to it, so the interceptor never writes it as an entity type. The label stays so
    /// the name is never rendered raw; the exception is re-checked by
    /// <see cref="DocumentedNonCapturedLabels_Should_RemainKnownAuditEntityTypes"/> so it cannot
    /// outlive its reason.
    /// </summary>
    private static readonly string[] DocumentedNonCapturedLabels = ["DurableCustody"];

    private readonly AuditRedactionService _service = new();

    [Fact]
    public void EntityTypeLabels_Should_CoverEveryAuditedEntityType_WhenAuditedEntitiesAreEnumerated()
    {
        // Arrange
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        List<string> auditedTypes = EnumerateAuditedEntityTypes(context);
        Dictionary<string, (string Ar, string En)> labels = ReadEntityTypeLabels();

        // Anti-vacuity: an empty or tiny enumeration would make this guard pass for the wrong
        // reason. Today the audited surface is 44 entities.
        auditedTypes.Count.ShouldBeGreaterThan(30, "The audited entity enumeration collapsed.");

        List<string> offenders = [];

        // Act
        foreach (string entityType in auditedTypes)
        {
            // The lookup falls back to the raw name, so a missing entry shows up as the name
            // itself. The English side cannot be compared that way: for a single-word type the
            // English label legitimately equals the type name ("User" -> "User").
            if (!labels.TryGetValue(entityType, out _))
            {
                offenders.Add(entityType + " -> no label");
                continue;
            }

            string displayAr = _service.GetEntityTypeDisplayAr(entityType);

            if (displayAr == entityType)
            {
                offenders.Add(entityType + " -> no Arabic label");
                continue;
            }

            if (string.IsNullOrWhiteSpace(displayAr) ||
                displayAr.Any(IsLatinLetter) ||
                !displayAr.Any(char.IsLetter))
            {
                offenders.Add(entityType + " -> '" + displayAr + "'");
            }
        }

        // Assert
        offenders.ShouldBeEmpty(
            "Every audited entity type must have an Arabic label; a missing label renders the raw " +
            "English entity name in the Arabic audit detail.");
    }

    [Fact]
    public void EntityTypeLabels_Should_NotContainLabels_ForEntitiesThatAreNeverAudited()
    {
        // Arrange
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        List<string> auditedTypes = EnumerateAuditedEntityTypes(context);
        Dictionary<string, (string Ar, string En)> labels = ReadEntityTypeLabels();

        // Act
        var offenders = labels.Keys
            .Where(key => !auditedTypes.Contains(key, StringComparer.Ordinal) &&
                          !DocumentedNonCapturedLabels.Contains(key, StringComparer.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        // Assert
        offenders.ShouldBeEmpty(
            "Every entity-type label must name an entity the audit interceptor actually captures; " +
            "a label for an unaudited entity is dead weight that hides a renamed or retired type.");
    }

    [Fact]
    public void EntityTypeLabels_Should_NotContainLatinLettersOrEmptyArabic_ForEveryEntry()
    {
        // Arrange
        Dictionary<string, (string Ar, string En)> labels = ReadEntityTypeLabels();

        // Act
        List<string> offenders = [];

        foreach ((string entityType, (string Ar, string En) label) in labels)
        {
            if (string.IsNullOrWhiteSpace(label.Ar) ||
                label.Ar.Any(IsLatinLetter) ||
                !label.Ar.Any(char.IsLetter))
            {
                offenders.Add(entityType + " -> '" + label.Ar + "'");
            }

            if (string.IsNullOrWhiteSpace(label.En))
            {
                offenders.Add(entityType + " -> empty English label");
            }
        }

        // Assert
        offenders.ShouldBeEmpty(
            "Every entity-type label must carry a non-empty Arabic text with no Latin letters.");
    }

    [Fact]
    public void DocumentedNonCapturedLabels_Should_RemainKnownAuditEntityTypes()
    {
        // The exception above exists only because the name is still a legal audit entity type.
        // When it leaves the audit domain the exception (and its label) must go with it.
        foreach (string entityType in DocumentedNonCapturedLabels)
        {
            KnownAuditEntityTypes.IsKnown(entityType).ShouldBeTrue(
                entityType + " is documented as a never-captured audit type name; when it leaves the " +
                "audit domain the documented exception must be removed as well.");
        }
    }

    /// <summary>
    /// Reads the private static label dictionary. The lookup must use the Static flag and the
    /// exact field name: reading a non-existent field would leave the enumeration empty and the
    /// guard would pass vacuously. Do not "simplify" this.
    /// </summary>
    private static Dictionary<string, (string Ar, string En)> ReadEntityTypeLabels()
    {
        FieldInfo field = typeof(AuditRedactionService).GetField(
            "EntityTypeLabels",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "AuditRedactionService.EntityTypeLabels was not found; the guard would pass vacuously.");

        object? raw = field.GetValue(null);

        return raw switch
        {
            Dictionary<string, (string Ar, string En)> typed => typed,
            _ => throw new InvalidOperationException(
                "AuditRedactionService.EntityTypeLabels was not a label dictionary; the guard would pass vacuously.")
        };
    }

    /// <summary>
    /// Enumerates the audited entity types from the live EF model, mirroring the interceptor's own
    /// lookup: a table-backed entity that <see cref="AuditEntityRegistry"/> maps to an audit
    /// entity type.
    /// </summary>
    private static List<string> EnumerateAuditedEntityTypes(ApplicationDbContext context)
    {
        AuditEntityRegistry registry = new();
        List<string> entityTypes = [];

        foreach (IEntityType entityType in context.Model.GetEntityTypes())
        {
            if (entityType.IsOwned() || entityType.GetTableName() is null)
            {
                continue;
            }

            if (registry.TryGet(entityType.ClrType, out AuditEntityRegistry.Mapping? mapping))
            {
                entityTypes.Add(mapping.EntityType);
            }
        }

        var auditedTypes = entityTypes
            .Distinct(StringComparer.Ordinal)
            .OrderBy(entityType => entityType, StringComparer.Ordinal)
            .ToList();

        return auditedTypes;
    }

    private static ApplicationDbContext BuildContextWithoutConnecting()
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();

        // Same provider and naming convention as the production registration in
        // DependencyInjection.AddInfrastructure, so the model matches the stored schema.
        optionsBuilder.UseNpgsql("Host=localhost;Database=dummy");
        optionsBuilder.UseSnakeCaseNamingConvention();

        return new ApplicationDbContext(optionsBuilder.Options, new NoOpDomainEventsDispatcher());
    }

    private static bool IsLatinLetter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private sealed class NoOpDomainEventsDispatcher : IDomainEventsDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
