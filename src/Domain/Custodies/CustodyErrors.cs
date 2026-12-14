using Domain.Common;
using SharedKernel;

namespace Domain.Custodies;

public static class CustodyErrors
{
    public static Error NotFound(Guid custodyId) => Error.NotFound("Custodies.NotFound", "لم يتم العثور على العهدة.", new { custody_id = custodyId });
    public static Error NoActiveCustody(Guid assetId) => Error.Problem("Custodies.NoActiveCustody", "ليس لدى الأصل عهدة نشطة.", new { asset_id = assetId });
    public static Error ActiveCustodyExists(Guid assetId) => Error.Conflict("Custodies.ActiveCustodyExists", "لدى الأصل عهدة نشطة مسبقًا.", new { asset_id = assetId });
    public static Error NotOperational(Guid custodyId) => Error.Problem("Custodies.NotOperational", "العهدة ليست تشغيلية.", new { custody_id = custodyId });
    public static Error HolderNotFound(PartyType holderType, Guid holderId) => Error.Problem("Custodies.HolderNotFound", "حامل العهدة غير موجود.", new { holder_type = holderType.ToString(), holder_id = holderId });
    public static Error HolderInactive(PartyType holderType, Guid holderId) => Error.Problem("Custodies.HolderInactive", "حامل العهدة غير نشط.", new { holder_type = holderType.ToString(), holder_id = holderId });
    public static readonly Error ExternalHolderNotSupported = Error.Problem("Custodies.ExternalHolderNotSupported", "لا يتم دعم الحاملين الخارجيين حتى يتوفر سجل رئيسي نشط لطرف خارجي.");
    public static Error RowVersionMismatch(Guid custodyId, int expected, int? current) => Error.Conflict("Custodies.RowVersionMismatch", "تغيّرت البيانات من قبل مستخدم آخر. حدّث الصفحة ثم أعد المحاولة.", new { custody_id = custodyId, expected_row_version = expected, current_row_version = current });
    public static Error CannotReverseChangedCustody(Guid custodyId) => Error.Conflict("Custodies.CannotReverseChangedCustody", "تغيّرت العهدة بعد العملية الأصلية ولا يمكن عكسها.", new { custody_id = custodyId });
    public static readonly Error IdentityRequired = Error.Problem("Custodies.IdentityRequired", "قيم معرّفات العهدة مطلوبة.");
    public static readonly Error HolderTypeInvalid = Error.Problem("Custodies.HolderTypeInvalid", "يجب أن يكون HolderType قيمة معروفة.");
    public static readonly Error CustodyKindInvalid = Error.Problem("Custodies.CustodyKindInvalid", "يجب أن يكون CustodyKind قيمة معروفة.");
    public static readonly Error StatusInvalid = Error.Problem("Custodies.StatusInvalid", "يجب أن يكون CustodyStatus قيمة معروفة.");
    public static readonly Error PersonalRequiresEmployee = Error.Problem("Custodies.PersonalRequiresEmployee", "العهدة الشخصية تتطلب حاملاً من الموظفين.");
    public static readonly Error OperationalRequiresNonEmployee = Error.Problem("Custodies.OperationalRequiresNonEmployee", "تتطلب العهدة التشغيلية حاملاً من نوع وحدة تنظيمية أو موقع أو خارجي.");
    public static readonly Error NotActive = Error.Problem("Custodies.NotActive", "يمكن إغلاق العهدة النشطة فقط.");
    public static readonly Error CloseTimeInvalid = Error.Problem("Custodies.CloseTimeInvalid", "يجب أن يكون وقت إغلاق العهدة بعد وقت فتحها.");
    public static readonly Error ReturnDocumentRequired = Error.Problem("Custodies.ReturnDocumentRequired", "مطلوب مستند إرجاع عند إغلاق العهدة للإرجاع.");
    public static readonly Error DisposalDocumentRequired = Error.Problem("Custodies.DisposalDocumentRequired", "مطلوب مستند إتلاف عند إغلاق العهدة للإتلاف.");
}
