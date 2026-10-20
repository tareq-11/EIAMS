using Application.Abstractions.Authorization;
using Domain.Common;

namespace Application.InventoryAdjustments;

/// <summary>
/// D-ADJ-01 / BDM v1.2.0: adjustments are manager-owned. Keepers hold document.create and
/// document.update but not document.post, which only manager roles receive at Warehouse scope,
/// so requiring document.post alongside the create/update code makes every adjustment write
/// manager-only while keepers keep their document.view-based read access.
/// </summary>
internal static class AdjustmentWriteAuthorization
{
    public static async Task<bool> CanCreateAsync(
        IScopeAuthorizationService authorizationService,
        Guid userId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
        => await authorizationService.HasPermissionInScopeAsync(
               userId, PermissionCodes.WarehouseDocuments.Create,
               ScopeType.Warehouse, warehouseId, cancellationToken)
           && await authorizationService.HasPermissionInScopeAsync(
               userId, PermissionCodes.WarehouseDocuments.Post,
               ScopeType.Warehouse, warehouseId, cancellationToken);

    public static async Task<bool> CanEditAsync(
        IScopeAuthorizationService authorizationService,
        Guid userId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
        => await authorizationService.HasPermissionInScopeAsync(
               userId, PermissionCodes.WarehouseDocuments.Edit,
               ScopeType.Warehouse, warehouseId, cancellationToken)
           && await authorizationService.HasPermissionInScopeAsync(
               userId, PermissionCodes.WarehouseDocuments.Post,
               ScopeType.Warehouse, warehouseId, cancellationToken);
}
