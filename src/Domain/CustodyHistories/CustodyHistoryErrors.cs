using SharedKernel;

namespace Domain.CustodyHistories;

public static class CustodyHistoryErrors
{
    public static readonly Error IdentityRequired = Error.Problem("CustodyHistories.IdentityRequired", "قيم معرّفات سجل العهدة مطلوبة.");
    public static readonly Error StatusInvalid = Error.Problem("CustodyHistories.StatusInvalid", "يجب أن تكون حالات سجل العهدة قيماً معروفة.");
    public static readonly Error TransitionInvalid = Error.Problem("CustodyHistories.TransitionInvalid", "يجب أن يسجل سجل العهدة انتقالاً فعلياً للحالة.");
    public static readonly Error NoteTooLong = Error.Problem("CustodyHistories.NoteTooLong", "لا يمكن أن تتجاوز ملاحظة سجل العهدة 300 حرف.");
}
