using SharedKernel;

namespace Domain.DocumentLines;

public static class DocumentLineAssetInputErrors
{
    public static readonly Error IdentityRequired = Error.Problem(
        "DocumentLines.AssetInputIdentityRequired",
        "Captured asset identity values are required.");

    public static Error UnitIndexInvalid(Guid documentLineId, int unitIndex) => Error.Problem(
        "DocumentLines.AssetInputUnitIndexInvalid",
        "UnitIndex must be zero or greater and unique within the line.",
        new { document_line_id = documentLineId, unit_index = unitIndex });

    public static Error AssetNumberTooLong(Guid documentLineId, int unitIndex, int maximum) => Error.Problem(
        "DocumentLines.AssetInputAssetNumberTooLong",
        $"A captured asset number cannot exceed {maximum} characters.",
        new { document_line_id = documentLineId, unit_index = unitIndex, maximum });

    public static Error SerialNumberTooLong(Guid documentLineId, int unitIndex, int maximum) => Error.Problem(
        "DocumentLines.AssetInputSerialNumberTooLong",
        $"A captured serial number cannot exceed {maximum} characters.",
        new { document_line_id = documentLineId, unit_index = unitIndex, maximum });
}