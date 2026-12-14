using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Pagination;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryBalances.GetMismatches;

internal static class InventoryBalanceMismatchScopeResolver
{
    public static async Task<Result<Guid[]>> ResolveAsync(
        IApplicationDbContext context,
        IScopeAuthorizationService authorization,
        Guid userId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
    {
        if (!await authorization.HasPermissionAsync(
                userId, PermissionCodes.Inventory.BalanceVerify, cancellationToken))
        {
            return Result.Failure<Guid[]>(InventoryBalanceMismatchErrors.VerifyForbidden);
        }

        WarehousePermissionScope scope = await authorization.GetWarehousePermissionScopeAsync(
            userId, PermissionCodes.Inventory.BalanceVerify, cancellationToken);

        if (warehouseId.HasValue)
        {
            bool allowed = scope.HasEnterpriseAccess
                ? await context.Warehouses.AsNoTracking().AnyAsync(
                    warehouse => warehouse.Id == warehouseId.Value, cancellationToken)
                : scope.WarehouseIds.Contains(warehouseId.Value);
            if (!allowed)
            {
                return Result.Failure<Guid[]>(InventoryBalanceMismatchErrors.WarehouseNotFound);
            }

            return Result.Success(new[] { warehouseId.Value });
        }

        Guid[] warehouseIds = scope.HasEnterpriseAccess
            ? await context.Warehouses.AsNoTracking()
                .OrderBy(warehouse => warehouse.Id)
                .Select(warehouse => warehouse.Id)
                .ToArrayAsync(cancellationToken)
            : scope.WarehouseIds.Order().ToArray();

        // Empty permission scope is a valid empty view, never an implicit organization scan.
        return Result.Success(warehouseIds);
    }
}

internal static class InventoryBalanceMismatchErrors
{
    public static readonly Error VerifyForbidden = Error.Forbidden(
        "InventoryBalances.VerifyForbidden",
        "لا يملك المستخدم الحالي صلاحية معاينة فروقات الأرصدة.");

    public static readonly Error RepairForbidden = Error.Forbidden(
        "InventoryBalances.RepairForbidden",
        "يلزم امتلاك صلاحيتي معاينة الفروقات وإصلاحها ضمن المستودع المحدد.");

    public static readonly Error WarehouseNotFound = Error.NotFound(
        "InventoryBalances.WarehouseNotFound",
        "لم يتم العثور على المستودع أو لا يمكن الوصول إليه.");
}
