using SharedKernel;

namespace Domain.AssetMovementHistories;

public static class AssetMovementHistoryErrors
{
    public static readonly Error IdentityRequired = Error.Problem("AssetMovementHistories.IdentityRequired", "مطلوب قيم معرّفات سجل حركة الأصول.");
    public static readonly Error MovementTypeInvalid = Error.Problem("AssetMovementHistories.MovementTypeInvalid", "يجب أن يكون AssetMovementType قيمة معروفة.");
}
