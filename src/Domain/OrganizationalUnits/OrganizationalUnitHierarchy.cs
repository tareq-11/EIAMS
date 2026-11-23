using SharedKernel;

namespace Domain.OrganizationalUnits;

/// <summary>
/// The single home of the organizational hierarchy rules. The Application handlers must call
/// these methods instead of re-implementing the checks, so every write path shares one rule set.
/// Direct database writes are not protected by these rules: the owner decision forbids a
/// database trigger, and that limit is documented with the module.
/// </summary>
public static class OrganizationalUnitHierarchy
{
    /// <summary>
    /// Validates a new unit against its parent: both units must belong to the same site and the
    /// parent type must sit strictly above the unit type. Level skipping is allowed, and a unit
    /// without a parent may use any type.
    /// </summary>
    public static Error? ValidateParent(
        OrganizationalUnitType unitType,
        OrganizationalUnitType parentType,
        Guid parentId,
        Guid parentSiteId,
        Guid unitSiteId)
    {
        if (parentSiteId != unitSiteId)
        {
            return OrganizationalUnitErrors.ParentInDifferentSite(parentId);
        }

        if (!OrganizationalUnitTypes.IsHigher(parentType, unitType))
        {
            return OrganizationalUnitErrors.ParentTypeNotHigher(parentType, unitType);
        }

        return null;
    }

    /// <summary>
    /// Validates a unit type change: the new type must stay strictly below the direct parent
    /// type and strictly above the type of every direct child.
    /// </summary>
    public static Error? ValidateTypeChange(
        OrganizationalUnitType newType,
        OrganizationalUnitType? parentType,
        IReadOnlyCollection<OrganizationalUnitType> directChildTypes)
    {
        if (parentType.HasValue && !OrganizationalUnitTypes.IsHigher(parentType.Value, newType))
        {
            return OrganizationalUnitErrors.ParentTypeNotHigher(parentType.Value, newType);
        }

        foreach (OrganizationalUnitType childType in directChildTypes)
        {
            if (!OrganizationalUnitTypes.IsHigher(newType, childType))
            {
                return OrganizationalUnitErrors.TypeChangeNotCompatible(newType, childType);
            }
        }

        return null;
    }
}
