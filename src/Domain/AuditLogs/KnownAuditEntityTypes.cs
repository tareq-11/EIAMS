namespace Domain.AuditLogs;

/// <summary>
/// The stable public names of entity types that may be referenced by an audit log entry. Values
/// mirror the aggregate/entity registry of the PRD; audit rows reference entities by name + id so
/// the log survives table renames in application code but stays queryable per type.
/// </summary>
public static class KnownAuditEntityTypes
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "User",
        "Role",
        "RolePermission",
        "RoleAllowedScopeType",
        "UserRoleScope",
        "Organization",
        "Site",
        "OrganizationalUnit",
        "Employee",
        "ExternalParty",
        "UnitOfMeasure",
        "MaterialDomain",
        "MaterialCategory",
        "MaterialFamily",
        "Material",
        "MaterialUnitConversion",
        "Warehouse",
        "WarehouseCapability",
        "WarehouseCapabilityOperation",
        "WarehouseMaterialSetting",
        "WarehouseDocument",
        "DocumentLine",
        "DocumentAttachment",
        "StockMovement",
        "InventoryBalance",
        "Asset",
        "AssetMovementHistory",
        "Custody",
        "CustodyHistory",
        "DocumentLineAssetSelection",
        // Captured per-unit identity for an asset-creating document line (one row
        // per unit, Receiving/Opening). AuditEntityRegistry maps it as a
        // WarehouseDocument detail, so AuditLog.Create validates this exact name;
        // omitting it here made every POST /warehouse-documents/complete-draft whose
        // line carried assetInputs fail with AuditLogs.EntityTypeInvalid at
        // SaveChanges (HTTP 500 SERVER_FAILURE), exactly like the
        // WarehouseInitializationState precedent below.
        "DocumentLineAssetInput",
        "ReceivingInfo",
        "IssueTo",
        "TransferInfo",
        "ReturnInfo",
        "InventoryCount",
        "InventoryCountLine",
        "InventoryCountScopeMaterial",
        "InventoryAdjustment",
        "AdjustmentLine",
        "TrackedMaterialUnit",
        "DurableCustodyAllocation",
        "DurableCustodyHistory",
        "DurableCustody",
        // D-OPEN-02: the explicit per-warehouse initialization state row that
        // records whether a warehouse has been initialized (with or without
        // stock), zero-stock-only, or reversed. The audit interceptor reads
        // its canonical name from AuditEntityRegistry; AuditLog.Create
        // validates the name against this allowlist, so omitting it here
        // makes every POST /warehouses/{id}/initialization fail with
        // AuditLogs.EntityTypeInvalid at SaveChanges.
        "WarehouseInitializationState"
    };

    public static bool IsKnown(string entityType) => All.Contains(entityType);
}
