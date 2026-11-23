using SharedKernel;

namespace Domain.OrganizationalUnits;

public static class OrganizationalUnitErrors
{
    public static Error NotFound(Guid organizationalUnitId) => Error.NotFound(
        "OrganizationalUnits.NotFound",
        $"The organizational unit with the Id = '{organizationalUnitId}' was not found");

    public static Error SiteNotFound(Guid siteId) => Error.NotFound(
        "OrganizationalUnits.SiteNotFound",
        $"The site with the Id = '{siteId}' was not found");

    public static Error ParentNotFound(Guid parentId) => Error.NotFound(
        "OrganizationalUnits.ParentNotFound",
        $"The parent organizational unit with the Id = '{parentId}' was not found");

    public static Error ParentInDifferentSite(Guid parentId) => Error.Problem(
        "OrganizationalUnits.ParentInDifferentSite",
        $"The parent organizational unit with the Id = '{parentId}' belongs to a different site");

    public static Error ParentInactive(Guid parentId) => Error.Conflict(
        "OrganizationalUnits.ParentInactive",
        $"The parent organizational unit with the Id = '{parentId}' is not active; activate the parent first.");

    public static Error ParentNotActiveForReactivate(Guid organizationalUnitId) => Error.Conflict(
        "OrganizationalUnits.ParentNotActiveForReactivate",
        $"The organizational unit with the Id = '{organizationalUnitId}' cannot be reactivated because an ancestor is not active; activate the parent first.");

    public static Error CodeConflictOnReactivate(string code) => Error.Conflict(
        "OrganizationalUnits.CodeConflictOnReactivate",
        $"The organizational unit code '{code}' conflicts with another active unit in this site after reactivation.");

    public static Error EmployeeBlocksDeactivate(Guid organizationalUnitId) => Error.Conflict(
        "OrganizationalUnits.EmployeeBlocksDeactivate",
        $"The organizational unit with the Id = '{organizationalUnitId}' or one of its descendants has assigned employees and cannot be deactivated.");

    public static Error CodeNotUnique(string code) => Error.Conflict(
        "OrganizationalUnits.CodeNotUnique",
        $"The organizational unit code '{code}' is already used by an active unit in this site");

    public static Error UnitTypeNotSupported(string unitType) => Error.Problem(
        "OrganizationalUnits.UnitTypeNotSupported",
        $"The organizational unit type '{unitType}' is not one of the approved organizational unit types");

    public static Error ParentTypeNotHigher(OrganizationalUnitType parentType, OrganizationalUnitType unitType) => Error.Problem(
        "OrganizationalUnits.ParentTypeNotHigher",
        $"The parent organizational unit type '{OrganizationalUnitTypes.ToArabic(parentType)}' must be higher than the organizational unit type '{OrganizationalUnitTypes.ToArabic(unitType)}'");

    public static Error TypeChangeNotCompatible(OrganizationalUnitType unitType, OrganizationalUnitType childType) => Error.Problem(
        "OrganizationalUnits.TypeChangeNotCompatible",
        $"The organizational unit type '{OrganizationalUnitTypes.ToArabic(unitType)}' is not compatible with the direct child organizational unit type '{OrganizationalUnitTypes.ToArabic(childType)}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "OrganizationalUnits.Forbidden",
        "You are not authorized to manage organizational units in this site.");
}
