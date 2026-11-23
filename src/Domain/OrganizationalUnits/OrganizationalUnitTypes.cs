using System.Collections.ObjectModel;

namespace Domain.OrganizationalUnits;

/// <summary>
/// The single source of truth for the organizational unit type vocabulary: the Arabic wire and
/// storage values, their rank, and the explicit conversion between them. Unknown values are
/// rejected; there is no silent fallback to a default type.
/// </summary>
public static class OrganizationalUnitTypes
{
    /// <summary>The persisted column length of the unit type (unchanged by this migration).</summary>
    public const int MaxLength = 50;

    private static readonly Dictionary<OrganizationalUnitType, string> ArabicByType =
        new()
        {
            [OrganizationalUnitType.Sector] = "قطاع",
            [OrganizationalUnitType.Directorate] = "مديرية",
            [OrganizationalUnitType.Department] = "إدارة",
            [OrganizationalUnitType.Division] = "قسم",
            [OrganizationalUnitType.Section] = "شعبة",
            [OrganizationalUnitType.Office] = "مكتب"
        };

    private static readonly Dictionary<string, OrganizationalUnitType> TypeByArabicValue =
        new(StringComparer.Ordinal)
        {
            ["قطاع"] = OrganizationalUnitType.Sector,
            ["مديرية"] = OrganizationalUnitType.Directorate,
            ["إدارة"] = OrganizationalUnitType.Department,
            ["قسم"] = OrganizationalUnitType.Division,
            ["شعبة"] = OrganizationalUnitType.Section,
            ["مكتب"] = OrganizationalUnitType.Office
        };

    /// <summary>The six approved Arabic values, ordered from the highest level to the lowest.</summary>
    public static ReadOnlyCollection<string> ArabicValues { get; } =
        new(ArabicByType.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList());

    /// <summary>The approved types, ordered from the highest level to the lowest.</summary>
    public static ReadOnlyCollection<OrganizationalUnitType> Ordered { get; } =
        new(ArabicByType.OrderBy(pair => pair.Key).Select(pair => pair.Key).ToList());

    /// <summary>The Arabic wire and storage value of the type.</summary>
    public static string ToArabic(OrganizationalUnitType unitType) => ArabicByType[unitType];

    /// <summary>The hierarchy rank of the type; a lower rank is a higher organisational level.</summary>
    public static int Rank(OrganizationalUnitType unitType) => (int)unitType;

    /// <summary>True when the parent type sits strictly above the child type.</summary>
    public static bool IsHigher(OrganizationalUnitType parentType, OrganizationalUnitType childType) =>
        Rank(parentType) < Rank(childType);

    /// <summary>
    /// Parses an Arabic unit type. Returns false for any value outside the approved vocabulary;
    /// no default type is ever assumed.
    /// </summary>
    public static bool TryParse(string? value, out OrganizationalUnitType unitType)
    {
        unitType = default;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return TypeByArabicValue.TryGetValue(value.Trim(), out unitType);
    }

    /// <summary>
    /// Converts a stored Arabic value into the type. Throws for any value outside the approved
    /// vocabulary so a legacy or corrupted row is never read as a valid type.
    /// </summary>
    public static OrganizationalUnitType FromArabic(string value)
    {
        if (!TryParse(value, out OrganizationalUnitType unitType))
        {
            throw new InvalidOperationException(
                $"The organizational unit type {"{value}"} is not one of the approved values.");
        }

        return unitType;
    }
}
