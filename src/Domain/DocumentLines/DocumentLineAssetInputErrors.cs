using SharedKernel;

namespace Domain.DocumentLines;

public static class DocumentLineAssetInputErrors
{
    public static readonly Error IdentityRequired = Error.Problem(
        "DocumentLines.AssetInputIdentityRequired",
        "مطلوب قيم معرّفات الأصول الملتقطة.");

    public static Error UnitIndexInvalid(Guid documentLineId, int unitIndex) => Error.Problem(
        "DocumentLines.AssetInputUnitIndexInvalid",
        "يجب أن يكون UnitIndex صفرًا أو أكبر وأن يكون فريدًا داخل البند.",
        new { document_line_id = documentLineId, unit_index = unitIndex });

    public static Error AssetNumberTooLong(Guid documentLineId, int unitIndex, int maximum) => Error.Problem(
        "DocumentLines.AssetInputAssetNumberTooLong",
        $"لا يمكن أن يتجاوز رقم الأصل الملتقط {maximum} حرفًا.",
        new { document_line_id = documentLineId, unit_index = unitIndex, maximum });

    public static Error SerialNumberTooLong(Guid documentLineId, int unitIndex, int maximum) => Error.Problem(
        "DocumentLines.AssetInputSerialNumberTooLong",
        $"لا يمكن أن يتجاوز الرقم التسلسلي الملتقط {maximum} حرفًا.",
        new { document_line_id = documentLineId, unit_index = unitIndex, maximum });
}