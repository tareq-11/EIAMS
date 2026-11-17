namespace Domain.Common;

/// <summary>
/// Classifies a line on an Opening warehouse document (D-OPEN-01).
/// </summary>
/// <remarks>
/// <para>
/// <b>Superseded:</b> <see cref="Correction"/> is a historical accident of record and is no
/// longer accepted in v1 (PRD §6.3, CONFLICT-104). Post-posting quantity corrections MUST
/// use the Adjustment document workflow. Only <see cref="Initial"/> survives in v1; any
/// line with <see cref="Correction"/> is rejected at submission and posting.
/// </para>
/// <para>
/// The enum value is retained so historical rows in <c>document_lines.opening_type</c>
/// remain queryable and so the migration that drops the constraint is reversible.
/// </para>
/// </remarks>
public enum OpeningType
{
    Initial,
    Correction
}
