using System.Text;

namespace Application.Abstractions.Policy;

/// <summary>
/// Arabic display text for the policy, blocker and advisory codes the document engine returns.
///
/// The system has no English users, so these codes own the user-visible text themselves: the wire
/// keeps one <c>reason</c>/<c>message</c> property and it carries Arabic. Keeping the mapping on
/// the server is what lets the client render a reason it did not invent, which is what the
/// signed-original gate requires of a disabled action.
///
/// The catalogue is keyed by the bare machine code (<c>PAPER_REFERENCE_REQUIRED</c>), but policy
/// blockers are labelled with the fully-qualified error code the domain emits
/// (<c>WarehouseDocuments.PaperReferenceRequired</c>), so <see cref="For"/> resolves both forms.
/// Bare codes are matched exactly (a mis-cased bare code is still a defect and surfaces as
/// <see cref="Unmapped"/>); a dotted code is additionally resolved by normalising its final
/// segment to the catalogue's UPPER_SNAKE key. An unmapped code still surfaces as
/// <see cref="Unmapped"/> rather than as English or as null, and never as an empty string.
/// </summary>
internal static class PolicyReasonAr
{
    public const string Unmapped = "تعذّر عرض سبب هذا القيد. راجع الصلاحيات لدى المسؤول.";

    private static readonly Dictionary<string, string> Catalogue =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PERMISSION_DENIED"] = "ليس لديك صلاحية تنفيذ هذا الإجراء على هذه الوثيقة.",
            ["STATE_NOT_ALLOWED"] = "حالة الوثيقة الحالية لا تسمح بهذا الإجراء.",
            ["STATE_OR_PERMISSION_NOT_ALLOWED"] =
                "لا تُتيح حالة الوثيقة ولا صلاحياتك تنفيذ هذا الإجراء.",

            ["DOCUMENT_NOT_FOUND"] = "الوثيقة غير موجودة ضمن نطاق صلاحيتك.",
            ["DOCUMENT_FORBIDDEN"] = "لا تملك صلاحية الوصول إلى هذه الوثيقة.",
            ["INVALID_TRANSITION"] = "انتقال الحالة المطلوب غير مسموح من الحالة الحالية.",
            ["DOCUMENT_NOT_EDITABLE"] = "الوثيقة غير قابلة للتعديل في حالتها الحالية.",
            ["ROW_VERSION_MISMATCH"] =
                "تم تعديل الوثيقة من قِبل مستخدم آخر. حدِّث الصفحة ثم أعد المحاولة.",
            ["LINES_REQUIRED"] = "يجب أن تحتوي الوثيقة على بند واحد على الأقل قبل الحفظ.",
            ["COMPLETE_DRAFT_UNSUPPORTED_TYPE"] = "نوع الوثيقة غير مدعوم في عملية الحفظ الذرّي.",
            ["COMPLETE_DRAFT_DETAILS_MISMATCH"] = "تفاصيل الوثيقة لا تطابق نوع الوثيقة المطلوب.",
            ["COMPLETE_DRAFT_ASSET_SELECTION_COUNT"] =
                "عدد الأصول المحددة يجب أن يساوي الكمية بالوحدة الأساسية للبند.",
            ["PAPER_REFERENCE_REQUIRED"] = "الرقم المرجعي الورقي مطلوب لهذه الوثيقة.",
            ["SIGNED_COPY_REQUIRED"] = "يجب رفع النسخة الورقية الموقّعة قبل الترحيل.",
            ["POSTING_STRATEGY_NOT_AVAILABLE"] = "استراتيجية الترحيل غير متاحة لنوع الوثيقة هذا.",
            ["ALREADY_REVERSED"] = "سبق ترحيل هذه الوثيقة بسند عكسي.",
            ["NOT_ELIGIBLE_FOR_REVERSAL"] = "الوثيقة غير مؤهلة للبناء العكسي في حالتها الحالية.",
            // D-ADJ-01: a disposal (Adjustment kind Disposal) is terminal — the domain refuses its
            // reversal with Disposals.ReversalNotAllowed, so the policy surfaces the same sentence.
            ["REVERSAL_NOT_ALLOWED"] = "سند الإعدام نهائي ولا يمكن عكسه.",
            ["REVERSAL_LINE_MISMATCH"] = "بنود السند العكسي لا تطابق بنود الوثيقة الأصلية.",
            ["REVERSAL_LINES_IMMUTABLE"] = "بنود الوثيقة المرحّلة غير قابلة للتعديل.",

            ["ACTIVE_SOFT_FREEZE"] = "يوجد جرد دوري جارٍ؛ جريان التنبيه لا يمنع الإجراء.",
            ["INSUFFICIENT_QUANTITY"] = "الكمية المتاحة غير كافية لإتمام الإخراج.",
            ["WAREHOUSE_CAPABILITY_MISSING"] = "المستودع لا يدعم العملية المطلوبة لهذه المادة.",
            ["SIGNED_ORIGINAL_MISSING"] = "لا توجد نسخة ورقية موقّعة صالحة.",
            ["SIGNED_ORIGINAL_INVALID"] = "النسخة الورقية موجودة لكنها غير صالحة.",
            ["SIGNED_ORIGINAL_IMMUTABLE"] = "لا يمكن تعديل النسخة الورقية بعد انتهاء نافذة التعديل.",

            ["NOT_FOUND"] = "العنصر المطلوب غير موجود ضمن نطاق صلاحيتك.",
            ["INACTIVE"] = "العنصر غير مُفعّل في الوقت الحالي.",
            ["CANNOT_HOLD_STOCK"] = "هذا المستودع غير مهيّأ لاحتساب المخزون.",
            ["MATERIAL_NOT_ACTIVE"] = "المادة المطلوبة غير مُفعّلة.",
            ["MATERIAL_FAMILY_NOT_ACTIVE"] = "عائلة المادة المطلوبة غير مُفعّلة.",
            ["MATERIAL_CATEGORY_NOT_ACTIVE"] = "تصنيف المادة المطلوبة غير مُفعّل.",
            ["MATERIAL_DOMAIN_NOT_ACTIVE"] = "المجال المادي المطلوب غير مُفعّل.",
            ["UNIT_NOT_FOUND"] = "وحدة القياس المطلوبة غير موجودة.",
            ["UNIT_CONVERSION_NOT_FOUND"] = "لا يوجد تحويل معتمد بين وحدة البند والوحدة الأساسية.",
            ["BASE_QUANTITY_MISMATCH"] = "الكمية بالوحدة الأساسية لا تطابق الوحدة المُدخلة.",
            ["LINE_TYPE_MISMATCH"] = "نوع البند لا يطابق تتبّع المادة المختارة.",
            ["POST_SCOPE_DENIED"] = "صلاحية الترحيل مطلوبة في كل مستودع من المستودعات المعنية.",
            ["REVERSE_SCOPE_DENIED"] = "صلاحية البناء العكسي مطلوبة في كل مستودع من المستودعات المعنية.",
            ["OPERATION_NOT_GRANTED"] = "المستودع غير مُصرّح له بهذه العملية لهذه المادة.",
            ["CAPABILITY_INACTIVE"] = "صلاحية المستودع لهذه المادة غير مُفعّلة.",
            ["POSTING_BLOCKED"] = "الترحيل موقوف بسبب جرد ساري بسياسة تجميد صارم يشمل هذه المادة.",
            ["RECEIVING_REVERSAL_BLOCKED_BY_DOWNSTREAM"] =
                "لا يمكن عكس سند الاستلام لوجود كميات صُرفت أو حُوّلت أو عُدّلت لاحقًا اعتمادًا عليه. صحّح ذلك عبر سند تسوية.",
            ["TRANSFER_REVERSAL_BLOCKED_BY_DOWNSTREAM"] =
                "لا يمكن عكس سند التحويل لأن الأصول المنقولة صُرفت أو حُوّلت لاحقًا أو لها حيازة سارية. صحّح ذلك عبر سند تسوية.",
        };

    /// <summary>Arabic text for <paramref name="code"/>, or the Arabic fallback when unmapped.</summary>
    public static string For(string? code)
    {
        if (code is null)
        {
            return Unmapped;
        }

        if (Catalogue.TryGetValue(code, out string? exact))
        {
            return exact;
        }

        // The policy engine labels blockers with the fully-qualified domain error code
        // (e.g. "WarehouseDocuments.PaperReferenceRequired") while the catalogue is keyed by the
        // bare UPPER_SNAKE code. Resolve the final segment of a dotted code; a bare mis-cased code
        // deliberately stays Unmapped so a machine code cannot silently miss the catalogue.
        int lastDot = code.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < code.Length - 1)
        {
            string segment = code[(lastDot + 1)..];
            if (Catalogue.TryGetValue(ToUpperSnake(segment), out string? dotted))
            {
                return dotted;
            }
        }

        return Unmapped;
    }

    private static string ToUpperSnake(string pascalCase)
    {
        var builder = new StringBuilder(pascalCase.Length + 4);

        for (int index = 0; index < pascalCase.Length; index++)
        {
            char current = pascalCase[index];

            if (char.IsUpper(current)
                && index > 0
                && (char.IsLower(pascalCase[index - 1])
                    || char.IsDigit(pascalCase[index - 1])
                    || index + 1 < pascalCase.Length && char.IsLower(pascalCase[index + 1])))
            {
                builder.Append('_');
            }

            builder.Append(char.ToUpperInvariant(current));
        }

        return builder.ToString();
    }
}
