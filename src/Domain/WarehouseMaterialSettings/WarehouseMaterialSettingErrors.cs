using SharedKernel;

namespace Domain.WarehouseMaterialSettings;

public static class WarehouseMaterialSettingErrors
{
    public static Error NotFound(Guid settingId) => Error.NotFound(
        "WarehouseMaterialSettings.NotFound",
        $"لم يتم العثور على إعداد مواد المستودع بالمعرّف '{settingId}'",
        new { setting_id = settingId });

    public static Error AlreadyExists(Guid warehouseId, Guid materialId) => Error.Conflict(
        "WarehouseMaterialSettings.AlreadyExists",
        "يوجد إعداد لهذه المادة في هذا المستودع مسبقًا.",
        new { warehouse_id = warehouseId, material_id = materialId });

    public static Error InvalidRange(decimal minQuantity, decimal maxQuantity) => Error.Problem(
        "WarehouseMaterialSettings.InvalidRange",
        "يجب أن تكون MinQuantity و MaxQuantity غير سالبتين، وألا يتجاوز MinQuantity قيمة MaxQuantity.",
        new { min_quantity = minQuantity, max_quantity = maxQuantity });

    public static Error WarehouseCannotHoldStock(Guid warehouseId) => Error.Problem(
        "WarehouseMaterialSettings.WarehouseCannotHoldStock",
        "لا يمكن للمستودع الاحتفاظ بمخزون، لذا لا يمكن إنشاء إعدادات المواد أو تفعيلها.",
        new { warehouse_id = warehouseId });

    public static Error MaterialNotFound(Guid materialId) => Error.NotFound(
        "WarehouseMaterialSettings.MaterialNotFound",
        $"لم يتم العثور على المادة بالمعرّف '{materialId}'",
        new { material_id = materialId });

    public static Error MaterialNotActive(Guid materialId) => Error.Problem(
        "WarehouseMaterialSettings.MaterialNotActive",
        "يجب أن تكون المادة مفعّلة لتكوين إعداد مستودع لها.",
        new { material_id = materialId });

    public static readonly Error Forbidden = Error.Forbidden(
        "WarehouseMaterialSettings.Forbidden",
        "لا تملك صلاحية إدارة إعدادات مواد المستودع.");
}
