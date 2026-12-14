using SharedKernel;

namespace Domain.TransferInfos;

public static class TransferPolicyErrors
{
    public static Error CrossGovernorateBlocked(
        Guid sourceWarehouseId,
        Guid destinationWarehouseId,
        string sourceGovernorateCode,
        string destinationGovernorateCode) => Error.Conflict(
            "TransferPolicies.CrossGovernorateBlocked",
            "تمنع السياسة التحويلات بين محافظات مختلفة.",
            new
            {
                source_warehouse_id = sourceWarehouseId,
                destination_warehouse_id = destinationWarehouseId,
                source_governorate_code = sourceGovernorateCode,
                destination_governorate_code = destinationGovernorateCode
            });

    public static Error GovernorateRequired(Guid sourceWarehouseId, Guid destinationWarehouseId) => Error.Problem(
        "TransferPolicies.GovernorateRequired",
        "يجب أن يكون لدى موقعي المستودعين رمز محافظة قبل تقييم سياسة التحويل.",
        new
        {
            source_warehouse_id = sourceWarehouseId,
            destination_warehouse_id = destinationWarehouseId
        });
}
