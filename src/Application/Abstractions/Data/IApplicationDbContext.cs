using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.AuditLogs;
using Domain.Custodies;
using Domain.CustodyHistories;
using Domain.DocumentAttachments;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.DocumentLifecycleEvents;
using Domain.DocumentSequences;
using Domain.DurableCustodies;
using Domain.DurableCustodyAllocations;
using Domain.Employees;
using Domain.ExternalParties;
using Domain.InventoryAdjustments;
using Domain.InventoryBalances;
using Domain.InventoryCounts;
using Domain.Idempotency;
using Domain.IssueTos;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.MaterialUnitConversions;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Permissions;
using Domain.ReceivingInfos;
using Domain.ReturnInfos;
using Domain.Roles;
using Domain.Sites;
using Domain.StockMovements;
using Domain.TrackedMaterialUnits;
using Domain.TransferInfos;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;

namespace Application.Abstractions.Data;

public interface IApplicationDbContext
{
    DbSet<User> Users { get; }
    DbSet<LoginFailureCounter> LoginFailureCounters { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<IdempotencyRecord> IdempotencyRecords { get; }
    DbSet<Organization> Organizations { get; }
    DbSet<Site> Sites { get; }
    DbSet<OrganizationalUnit> OrganizationalUnits { get; }
    DbSet<Employee> Employees { get; }
    DbSet<ExternalParty> ExternalParties { get; }
    DbSet<Role> Roles { get; }
    DbSet<RoleAllowedScopeType> RoleAllowedScopeTypes { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<PermissionAllowedScopeType> PermissionAllowedScopeTypes { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserRoleScope> UserRoleScopes { get; }
    DbSet<UnitOfMeasure> UnitsOfMeasure { get; }
    DbSet<MaterialDomain> MaterialDomains { get; }
    DbSet<MaterialCategory> MaterialCategories { get; }
    DbSet<MaterialFamily> MaterialFamilies { get; }
    DbSet<Material> Materials { get; }
    DbSet<MaterialUnitConversion> MaterialUnitConversions { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<WarehouseCapability> WarehouseCapabilities { get; }
    DbSet<WarehouseCapabilityOperation> WarehouseCapabilityOperations { get; }
    DbSet<WarehouseMaterialSetting> WarehouseMaterialSettings { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<WarehouseDocument> WarehouseDocuments { get; }
    DbSet<WarehouseInitializationState> WarehouseInitializationStates { get; }
    DbSet<DocumentLine> DocumentLines { get; }
    DbSet<DocumentLineAssetInput> DocumentLineAssetInputs { get; }
    DbSet<DocumentLifecycleEvent> DocumentLifecycleEvents { get; }
    DbSet<DocumentAttachment> DocumentAttachments { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<InventoryBalance> InventoryBalances { get; }
    DbSet<Asset> Assets { get; }
    DbSet<ReceivingInfo> ReceivingInfos { get; }
    DbSet<IssueTo> IssueTos { get; }
    DbSet<TransferInfo> TransferInfos { get; }
    DbSet<AssetMovementHistory> AssetMovementHistories { get; }
    DbSet<Custody> Custodies { get; }
    DbSet<CustodyHistory> CustodyHistories { get; }
    DbSet<TrackedMaterialUnit> TrackedMaterialUnits { get; }
    DbSet<DurableCustodyAllocation> DurableCustodyAllocations { get; }
    DbSet<DurableCustodyHistory> DurableCustodyHistories { get; }
    DbSet<DocumentLineAssetSelection> DocumentLineAssetSelections { get; }
    DbSet<ReturnInfo> ReturnInfos { get; }
    DbSet<AssetCurrentStatusView> AssetCurrentStatuses { get; }
    DbSet<InventoryCount> InventoryCounts { get; }
    DbSet<InventoryCountScopeMaterial> InventoryCountScopeMaterials { get; }
    DbSet<InventoryCountLine> InventoryCountLines { get; }
    DbSet<InventoryAdjustment> InventoryAdjustments { get; }
    DbSet<AdjustmentLine> AdjustmentLines { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<AuditLogEntry> AuditLogEntries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
