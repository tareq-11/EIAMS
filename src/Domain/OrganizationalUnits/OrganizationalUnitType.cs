namespace Domain.OrganizationalUnits;

/// <summary>
/// The organizational unit types approved for the System Setup module, ordered from the highest
/// organisational level to the lowest. The declaration order IS the hierarchy rank: a parent
/// type must be declared before (higher than) the type of its child. Level skipping is allowed,
/// so the rank is a strict ordering and not a distance measure.
/// </summary>
public enum OrganizationalUnitType
{
    Sector = 1,
    Directorate = 2,
    Department = 3,
    Division = 4,
    Section = 5,
    Office = 6
}
