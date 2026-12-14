using SharedKernel;

namespace Domain.Warehouses;

public static class WarehouseErrors
{
    public static Error NotFound(Guid warehouseId) => Error.NotFound(
        "Warehouses.NotFound",
        $"لم يتم العثور على المستودع بالمعرّف '{warehouseId}'",
        new { warehouse_id = warehouseId });

    public static Error CodeNotUnique(string code) => Error.Conflict(
        "Warehouses.CodeNotUnique",
        "رمز المستودع المقدم غير فريد",
        new { code });

    public static Error SiteNotFound(Guid siteId) => Error.NotFound(
        "Warehouses.SiteNotFound",
        $"لم يتم العثور على الموقع بالمعرّف '{siteId}'",
        new { site_id = siteId });

    public static Error SiteInactive(Guid siteId) => Error.Problem(
        "Warehouses.SiteInactive",
        $"الموقع بالمعرّف '{siteId}' غير مفعّل ولا يمكنه استقبال مستودع جديد.",
        new { site_id = siteId });

    public static Error OrganizationalUnitNotFound(Guid organizationalUnitId) => Error.NotFound(
        "Warehouses.OrganizationalUnitNotFound",
        $"لم يتم العثور على الوحدة التنظيمية بالمعرّف '{organizationalUnitId}'",
        new { organizational_unit_id = organizationalUnitId });

    public static Error OrganizationalUnitInactive(Guid organizationalUnitId) => Error.Problem(
        "Warehouses.OrganizationalUnitInactive",
        $"الوحدة التنظيمية بالمعرّف '{organizationalUnitId}' غير مفعّلة.",
        new { organizational_unit_id = organizationalUnitId });

    public static Error OrganizationalUnitInDifferentSite(Guid organizationalUnitId, Guid siteId) => Error.Conflict(
        "Warehouses.OrganizationalUnitInDifferentSite",
        "يجب أن ينتمي المسؤول الإداري للمستودع إلى الموقع نفسه الذي ينتمي إليه المستودع.",
        new { organizational_unit_id = organizationalUnitId, site_id = siteId });

    public static Error Inactive(Guid warehouseId) => Error.Problem(
        "Warehouses.Inactive",
        $"المستودع بالمعرّف '{warehouseId}' غير نشط.",
        new { warehouse_id = warehouseId });

    public static Error CannotHoldStock(Guid warehouseId) => Error.Problem(
        "Warehouses.CannotHoldStock",
        $"لا يمكن للمستودع بالمعرّف '{warehouseId}' الاحتفاظ بمخزون.",
        new { warehouse_id = warehouseId });

    public static Error CapabilityReviewRequired(Guid warehouseId) => Error.Conflict(
        "Warehouses.CapabilityReviewRequired",
        "لا يمكن تفعيل المستودع في وضع القدرة حتى تتم مراجعة منح عمليات المخزون الموجودة لديه.",
        new { warehouse_id = warehouseId });

    public static Error RowVersionMismatch(Guid warehouseId, int expectedRowVersion, int? currentRowVersion) => Error.Conflict(
        "Warehouses.RowVersionMismatch",
        "تم تعديل المستودع بواسطة طلب آخر؛ أعد التحميل وحاول مجددًا.",
        new
        {
            warehouse_id = warehouseId,
            expected_row_version = expectedRowVersion,
            current_row_version = currentRowVersion
        });

    public static readonly Error Forbidden = Error.Forbidden(
        "Warehouses.Forbidden",
        "لا تملك صلاحية إدارة المستودعات.");
}
