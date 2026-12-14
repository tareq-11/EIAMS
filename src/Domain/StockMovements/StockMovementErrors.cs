using SharedKernel;

namespace Domain.StockMovements;

public static class StockMovementErrors
{
    public static readonly Error Forbidden = Error.Forbidden(
        "StockMovements.Forbidden",
        "لا يمكن للمستخدم الحالي عرض حركات المخزون في أي مستودع.");

    public static Error NotFound(Guid movementId) => Error.NotFound(
        "StockMovements.NotFound",
        $"لم يتم العثور على حركة المخزون بالمعرّف '{movementId}'.",
        new { movement_id = movementId });

    public static readonly Error DeltaMustNotBeZero = Error.Problem(
        "StockMovements.DeltaMustNotBeZero",
        "يجب ألا يكون فرق كمية حركة المخزون صفرًا.");

    public static Error DuplicatePosting(Guid documentId, Guid lineId) => Error.Conflict(
        "StockMovements.DuplicatePosting",
        "توجد حركة من هذا النوع لهذا البند من المستند مسبقًا؛ ولا يمكن تكرار الترحيل.",
        new { document_id = documentId, line_id = lineId });

    public static Error DuplicatePosting(Guid documentId) => Error.Conflict(
        "StockMovements.DuplicatePosting",
        "توجد بالفعل حركة أو أكثر لهذا المستند؛ لا يمكن تكرار الترحيل.",
        new { document_id = documentId });
}
