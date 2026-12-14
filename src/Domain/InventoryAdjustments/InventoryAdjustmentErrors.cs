using SharedKernel;

namespace Domain.InventoryAdjustments;

public static class InventoryAdjustmentErrors
{
    public static Error NotFound(Guid documentId) => Error.NotFound("InventoryAdjustments.NotFound", "لم يتم العثور على تسوية الجرد.", new { document_id = documentId });
    public static Error Required(Guid documentId) => Error.Problem("InventoryAdjustments.Required", "مطلوب تفاصيل التسوية.", new { document_id = documentId });
    public static Error WrongDocumentType(Guid documentId) => Error.Problem("InventoryAdjustments.WrongDocumentType", "لا يمكن إرفاق تفاصيل التسوية إلا بمستند التسوية.", new { document_id = documentId });
    public static readonly Error IdentityRequired = Error.Problem("InventoryAdjustments.IdentityRequired", "مطلوب معرّف التسوية.");
    public static readonly Error KindInvalid = Error.Problem("InventoryAdjustments.KindInvalid", "نوع التسوية غير صالح.");
    public static readonly Error CountIdRequired = Error.Problem("InventoryAdjustments.CountIdRequired", "يجب أن تشير تسوية فروق الجرد إلى جردها المغلق.");
    public static readonly Error CountIdForbidden = Error.Problem("InventoryAdjustments.CountIdForbidden", "يمكن لتسوية انحراف الجرد فقط الإشارة إلى الجرد.");
    public static readonly Error ReasonRequired = Error.Problem("InventoryAdjustments.ReasonRequired", "مطلوب سبب التسوية.");
    public static readonly Error ReasonTooLong = Error.Problem("InventoryAdjustments.ReasonTooLong", "لا يمكن أن يتجاوز سبب التسوية 500 حرف.");
    public static Error InvalidTransition(Guid adjustmentId) => Error.Problem("InventoryAdjustments.InvalidTransition", "لا يمكن نقل التسوية إلى الحالة المطلوبة.", new { adjustment_id = adjustmentId });
    public static Error AlreadyExistsForCount(Guid countId) => Error.Conflict("InventoryAdjustments.AlreadyExistsForCount", "توجد تسوية لهذا الجرد مسبقًا.", new { count_id = countId });
    public static Error DisposalReversalNotAllowed(Guid adjustmentId) => Error.Conflict("Disposals.ReversalNotAllowed", "الإتلاف نهائي ولا يمكن التراجع عنه.", new { adjustment_id = adjustmentId });
    public static Error CountSourceDrifted(Guid countId) => Error.Conflict(
        "InventoryAdjustments.CountSourceDrifted",
        "لم تعد التسوية تطابق جردها المغلق تماماً.",
        new { count_id = countId });
    /// <summary>
    /// One adjusted draft line whose material exists in the count's variance but disagrees with
    /// the count line: each material is classified exactly once (missing / extra / mismatched),
    /// so the message never lists the same material twice.
    /// </summary>
    public sealed record CountVarianceLineMismatch(
        Guid MaterialId,
        decimal ExpectedDifference,
        string? ExpectedReason,
        decimal ActualDifference,
        string? ActualReason);

    public static Error CountVarianceMismatch(
        Guid countId,
        IReadOnlyList<Guid> missingMaterialIds,
        IReadOnlyList<Guid> extraMaterialIds,
        IReadOnlyList<CountVarianceLineMismatch> mismatchedLines)
    {
        var problems = new List<string>(3);
        if (missingMaterialIds.Count > 0)
        {
            problems.Add(
                $"بنود ناقصة: يحتوي الجرد على بنود فروق لمواد [{string.Join(", ", missingMaterialIds)}] لا تحتويها التسوية — أنشئ بنداً لكل منها بالفرق الكمي نفسه وانسخ سبب الفرق من بند الجرد.");
        }

        if (extraMaterialIds.Count > 0)
        {
            problems.Add(
                $"بنود زائدة: تحتوي التسوية على بنود لمواد [{string.Join(", ", extraMaterialIds)}] لا يوجد لها بند فرق في هذا الجرد المغلق — احذف هذه البنود؛ فهي لا تخص هذه التسوية.");
        }

        if (mismatchedLines.Count > 0)
        {
            problems.Add(
                $"بنود مختلفة: بنود التسوية لمواد [{string.Join(", ", mismatchedLines.Select(item => item.MaterialId))}] تختلف عن بند الجرد المقابل (الفرق والسبب المتوقعان في التفاصيل) — اضبط الفرق المذكور هناك وانسخ سبب فرق بند الجرد حرفياً.");
        }

        return Error.Problem(
            "InventoryAdjustments.CountVarianceMismatch",
            $"بنود التسوية لا تطابق هذا الجرد المغلق ({countId}). {string.Join(" ", problems)}",
            new
            {
                count_id = countId,
                missing_material_ids = missingMaterialIds.ToArray(),
                extra_material_ids = extraMaterialIds.ToArray(),
                mismatched_lines = mismatchedLines.Select(item => new
                {
                    material_id = item.MaterialId,
                    expected_difference = item.ExpectedDifference,
                    expected_reason = item.ExpectedReason,
                    actual_difference = item.ActualDifference,
                    actual_reason = item.ActualReason,
                }).ToArray(),
            });
    }
    public static Error CountLinkedImmutable(Guid adjustmentId) => Error.Conflict(
        "InventoryAdjustments.CountLinkedImmutable",
        "لا يمكن تحرير البنود المنشأة من الجرد يدوياً.",
        new { adjustment_id = adjustmentId });

    public static Error CountVarianceLinesRequired(Guid countId) => Error.Problem(
        "InventoryAdjustments.CountVarianceLinesRequired",
        "يجب إنشاء تسوية فروق الجرد مع البنود: يجب أن تطابق بنودها بنود فروق الجرد ولا يمكن إضافتها لاحقًا.",
        new { count_id = countId });
}
