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
    public static async Task<bool> HasCreateAndPostPermissionsAsync(
        IScopeAuthorizationService authorizationService,
        Guid userId,
        CancellationToken cancellationToken)
        => await authorizationService.HasPermissionAsync(
               userId, PermissionCodes.WarehouseDocuments.Create, cancellationToken)
           && await authorizationService.HasPermissionAsync(
               userId, PermissionCodes.WarehouseDocuments.Post, cancellationToken);

    public static async Task<bool> HasEditAndPostPermissionsAsync(
        IScopeAuthorizationService authorizationService,
        Guid userId,
        CancellationToken cancellationToken)
        => await authorizationService.HasPermissionAsync(
               userId, PermissionCodes.WarehouseDocuments.Edit, cancellationToken)
           && await authorizationService.HasPermissionAsync(
               userId, PermissionCodes.WarehouseDocuments.Post, cancellationToken);
}
