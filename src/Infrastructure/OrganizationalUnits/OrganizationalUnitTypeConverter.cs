using Domain.OrganizationalUnits;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Infrastructure.OrganizationalUnits;

/// <summary>
/// The explicit conversion between the organizational unit type and its Arabic storage value.
/// The database column stays a character varying(50) column: only the CLR representation changes,
/// so no data migration is required for the column itself. A stored value outside the approved
/// vocabulary is rejected on read instead of being mapped to a fallback type.
/// </summary>
internal sealed class OrganizationalUnitTypeConverter : ValueConverter<OrganizationalUnitType, string>
{
    public OrganizationalUnitTypeConverter()
        : base(unitType => OrganizationalUnitTypes.ToArabic(unitType),
               arabicValue => OrganizationalUnitTypes.FromArabic(arabicValue))
    {
    }
}
