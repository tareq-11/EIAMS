using SharedKernel;

namespace Domain.InventoryBalances;

public static class InventoryBalanceErrors
{
    public static readonly Error Forbidden = Error.Forbidden(
        "InventoryBalances.Forbidden",
        "لا يمكن للمستخدم الحالي عرض أرصدة المخزون في أي مستودع.");

    public static Error NotFound(Guid balanceId) => Error.NotFound(
        "InventoryBalances.NotFound",
        $"لم يتم العثور على رصيد المخزون بالمعرّف '{balanceId}'.",
        new { balance_id = balanceId });

    public static Error NegativeQuantity(Guid warehouseId, Guid materialId, decimal quantity) => Error.Problem(
        "InventoryBalances.NegativeQuantity",
        "لا يمكن أن تصبح كمية رصيد الجرد سالبة.",
        new { warehouse_id = warehouseId, material_id = materialId, quantity });

    public static Error InsufficientQuantity(Guid warehouseId, Guid materialId, decimal available, decimal requested) =>
        Error.Problem(
            "InventoryBalances.InsufficientQuantity",
            "الكمية المطلوبة تتجاوز الرصيد المتاح.",
            new
            {
                warehouse_id = warehouseId,
                material_id = materialId,
                available_quantity = available,
                requested_quantity = requested
            });
}
