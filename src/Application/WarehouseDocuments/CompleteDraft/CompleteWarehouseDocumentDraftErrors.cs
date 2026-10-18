using Domain.WarehouseDocuments;
using SharedKernel;

namespace Application.WarehouseDocuments.CompleteDraft;

/// <summary>
/// Complete-draft contract errors owned by this command rather than by a domain
/// aggregate (same placement as <see cref="OpeningDocumentErrors"/> owns the
/// domain-level copy, but raised before any aggregate exists).
/// <para>
/// The <c>opening as-of date</c> pair reuses the exact dotted machine codes the
/// domain already emits for the same decisions — the post/submit gate's
/// <see cref="OpeningDocumentErrors.OpeningAsOfDateRequired"/> (D-OPEN-02,
/// PRD §6.4) and <c>WarehouseDocumentErrors.CompleteDraftDetailsMismatch</c> —
/// so one code keeps one meaning across create, submit and post. The parity with
/// those domain codes is pinned by
/// <c>CompleteWarehouseDocumentDraftOpeningAsOfDateTests</c>.
/// </para>
/// <para>
/// The messages are Arabic because these codes own the user-visible text
/// themselves: the wire keeps one <c>message</c> property and it carries Arabic
/// (same policy as <c>PolicyReasonAr</c> and
/// <c>WarehouseDocumentErrors.ReceivingReversalBlockedByDownstream</c>).
/// </para>
/// </summary>
public static class CompleteWarehouseDocumentDraftErrors
{
    /// <summary>
    /// An Opening draft is being created without <c>openingAsOfDate</c>, the
    /// cut-off date the inventory physically represents (PRD §6.4). Code parity:
    /// <see cref="OpeningDocumentErrors.OpeningAsOfDateRequired(Guid)"/>.
    /// </summary>
    public static readonly Error OpeningAsOfDateRequired = Error.Problem(
        "OpeningDocuments.OpeningAsOfDateRequired",
        "سند الرصيد الافتتاحي يجب أن يحدد تاريخ القياس الفعلي للرصيد (تاريخ الافتتاح).");

    /// <summary>
    /// A non-Opening draft carried <c>openingAsOfDate</c>. The field is specific
    /// to Opening documents, so this is a details mismatch. Code parity:
    /// <c>WarehouseDocumentErrors.CompleteDraftDetailsMismatch</c>.
    /// </summary>
    public static readonly Error OpeningAsOfDateNotAllowed = Error.Problem(
        "WarehouseDocuments.CompleteDraftDetailsMismatch",
        "تاريخ الرصيد الافتتاحي يخص سندات الرصيد الافتتاحي فقط؛ لا يجوز إرساله مع بقية أنواع المستندات.");
}
