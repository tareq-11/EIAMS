namespace Application.Abstractions.Policy;

/// <summary>
/// Arabic display text for the policy, blocker and advisory codes the document engine returns.
///
/// The system has no English users, so these codes own the user-visible text themselves: the wire
/// keeps one <c>reason</c>/<c>message</c> property and it carries Arabic. Keeping the mapping on
/// the server is what lets the client render a reason it did not invent, which is what the
/// signed-original gate requires of a disabled action.
///
/// Codes are matched exactly. An unmapped code is still a defect, so it surfaces as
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
            ["REVERSAL_LINE_MISMATCH"] = "بنود السند العكسي لا تطابق بنود الوثيقة الأصلية.",
            ["REVERSAL_LINES_IMMUTABLE"] = "بنود الوثيقة المرحّلة غير قابلة للتعديل.",

            ["ACTIVE_SOFT_FREEZE"] = "يوجد جرد دوري جارٍ؛ جريان التنبيه لا يمنع الإجراء.",
            ["INSUFFICIENT_QUANTITY"] = "الكمية المتاحة غير كافية لإتمام الإخراج.",
            ["WAREHOUSE_CAPABILITY_MISSING"] = "المستودع لا يدعم العملية المطلوبة لهذه المادة.",
            ["SIGNED_ORIGINAL_MISSING"] = "لا توجد نسخة ورقية موقّعة صالحة.",
            ["SIGNED_ORIGINAL_INVALID"] = "النسخة الورقية موجودة لكنها غير صالحة.",
            ["SIGNED_ORIGINAL_IMMUTABLE"] = "لا يمكن تعديل النسخة الورقية بعد انتهاء نافذة التعديل.",
        };

    /// <summary>Arabic text for <paramref name="code"/>, or the Arabic fallback when unmapped.</summary>
    public static string For(string? code) =>
        code is not null && Catalogue.TryGetValue(code, out string? arabic) ? arabic : Unmapped;
}