using SharedKernel;

namespace Domain.WarehouseCapabilities;

public static class WarehouseCapabilityErrors
{
    public static Error NotFound(Guid capabilityId) => Error.NotFound(
        "WarehouseCapabilities.NotFound",
        $"لم يتم العثور على قدرة المستودع بالمعرّف '{capabilityId}'",
        new { capability_id = capabilityId });

    public static Error AlreadyGranted(Guid warehouseId, Guid materialDomainId) => Error.Conflict(
        "WarehouseCapabilities.AlreadyGranted",
        "لدى المستودع مجال المواد هذا ممنوحًا ونشطًا مسبقًا.",
        new { warehouse_id = warehouseId, material_domain_id = materialDomainId });

    public static Error AlreadyRevoked(Guid capabilityId) => Error.Conflict(
        "WarehouseCapabilities.AlreadyRevoked",
        "قدرة المستودع غير نشطة مسبقًا.",
        new { capability_id = capabilityId });

    public static Error MaterialDomainNotFound(Guid materialDomainId) => Error.NotFound(
        "WarehouseCapabilities.MaterialDomainNotFound",
        $"لم يتم العثور على مجال المادة بالمعرّف '{materialDomainId}'",
        new { material_domain_id = materialDomainId });

    public static Error MaterialDomainInactive(Guid materialDomainId) => Error.Problem(
        "WarehouseCapabilities.MaterialDomainInactive",
        "مجال المادة غير مفعّل ولا يمكن منحه لمستودع.",
        new { material_domain_id = materialDomainId });

    public static Error NotGranted(Guid warehouseId, Guid materialDomainId) => Error.Problem(
        "WarehouseCapabilities.NotGranted",
        $"لا يملك المستودع بالمعرّف '{warehouseId}' قدرة نشطة لـ " +
        $"مجال المواد بالمعرّف '{materialDomainId}'.",
        new { warehouse_id = warehouseId, material_domain_id = materialDomainId });

    public static readonly Error Forbidden = Error.Forbidden(
        "WarehouseCapabilities.Forbidden",
        "لا تملك صلاحية إدارة قدرات المستودع.");
}
