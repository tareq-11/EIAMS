using SharedKernel;

namespace Application.Reports;

public static class ReportErrors
{
    public static readonly Error Forbidden = Error.Forbidden(
        "Reports.Forbidden",
        "لا يمكن للمستخدم الحالي عرض هذا التقرير في أي مستودع.");
}
