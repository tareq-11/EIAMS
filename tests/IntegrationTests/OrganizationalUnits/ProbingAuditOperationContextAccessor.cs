using Application.Abstractions.Audit;
using Application.OrganizationalUnits.SetStatus;

namespace IntegrationTests.OrganizationalUnits;

/// <summary>
/// Test-only decorator around the production audit operation accessor. While
/// <see cref="AuditFailureProbe"/> is armed, the next synthetic subject emitted by
/// SetOrganizationalUnitStatusCommand is additionally recorded with an entity type that is not on
/// the audit allowlist. The header created during the command's second SaveChanges then fails
/// AuditLog.Create validation, so the surrounding transaction must roll the state writes back.
/// Unarmed, this decorator is an exact pass-through.
/// </summary>
internal sealed class ProbingAuditOperationContextAccessor(IAuditOperationContextAccessor inner)
    : IAuditOperationContextAccessor
{
    private const string PoisonEntityType = "UnknownAuditFailureProbe_NotRegistered";

    public AuditOperationDescriptor? Current => inner.Current;

    public IDisposable BeginScope(AuditOperationDescriptor descriptor) => inner.BeginScope(descriptor);

    public void RecordSynthetic(AuditSyntheticSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (string.Equals(subject.CommandName, nameof(SetOrganizationalUnitStatusCommand), StringComparison.Ordinal)
            && AuditFailureProbe.TryConsume())
        {
            inner.RecordSynthetic(subject with { EntityType = PoisonEntityType });
        }

        // The normal subject always flows through; unarmed runs are exact pass-throughs.
        inner.RecordSynthetic(subject);
    }
}

/// <summary>One-shot, thread-safe arming switch for the audit-failure integration test.</summary>
internal static class AuditFailureProbe
{
    private static int armed;

    internal static void Arm()
    {
        Interlocked.Exchange(ref armed, 1);
    }

    internal static void Disarm()
    {
        Interlocked.Exchange(ref armed, 0);
    }

    internal static bool TryConsume() => Interlocked.Exchange(ref armed, 0) == 1;
}
