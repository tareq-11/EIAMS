using SharedKernel;

namespace Domain.InventoryAdjustments;

public static class InventoryAdjustmentErrors
{
    public static Error NotFound(Guid documentId) => Error.NotFound("InventoryAdjustments.NotFound", "Inventory adjustment was not found.", new { document_id = documentId });
    public static Error Required(Guid documentId) => Error.Problem("InventoryAdjustments.Required", "Adjustment details are required.", new { document_id = documentId });
    public static Error WrongDocumentType(Guid documentId) => Error.Problem("InventoryAdjustments.WrongDocumentType", "Adjustment details can only be attached to an Adjustment document.", new { document_id = documentId });
    public static readonly Error IdentityRequired = Error.Problem("InventoryAdjustments.IdentityRequired", "Adjustment identity is required.");
    public static readonly Error KindInvalid = Error.Problem("InventoryAdjustments.KindInvalid", "Adjustment kind is invalid.");
    public static readonly Error CountIdRequired = Error.Problem("InventoryAdjustments.CountIdRequired", "A count variance adjustment must reference its closed inventory count.");
    public static readonly Error CountIdForbidden = Error.Problem("InventoryAdjustments.CountIdForbidden", "Only a count variance adjustment can reference an inventory count.");
    public static readonly Error ReasonRequired = Error.Problem("InventoryAdjustments.ReasonRequired", "Adjustment reason is required.");
    public static readonly Error ReasonTooLong = Error.Problem("InventoryAdjustments.ReasonTooLong", "Adjustment reason cannot exceed 500 characters.");
    public static Error InvalidTransition(Guid adjustmentId) => Error.Problem("InventoryAdjustments.InvalidTransition", "The adjustment cannot move to the requested state.", new { adjustment_id = adjustmentId });
    public static Error AlreadyExistsForCount(Guid countId) => Error.Conflict("InventoryAdjustments.AlreadyExistsForCount", "An adjustment already exists for this count.", new { count_id = countId });
    public static Error DisposalReversalNotAllowed(Guid adjustmentId) => Error.Conflict("Disposals.ReversalNotAllowed", "A disposal is terminal and cannot be reversed.", new { adjustment_id = adjustmentId });
    public static Error CountSourceDrifted(Guid countId) => Error.Conflict(
        "InventoryAdjustments.CountSourceDrifted",
        "The adjustment no longer exactly matches its closed inventory count.",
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
                $"missing lines: the count has variance lines for materials [{string.Join(", ", missingMaterialIds)}] that the adjustment does not have — create one line for each with the same quantity difference and the variance reason copied from the count line.");
        }

        if (extraMaterialIds.Count > 0)
        {
            problems.Add(
                $"extra lines: the adjustment has lines for materials [{string.Join(", ", extraMaterialIds)}] that this closed count has no variance line for — remove those lines; they do not belong to this adjustment.");
        }

        if (mismatchedLines.Count > 0)
        {
            problems.Add(
                $"mismatched lines: the adjustment's lines for materials [{string.Join(", ", mismatchedLines.Select(item => item.MaterialId))}] disagree with their count line (the expected difference and reason are in the details) — set the difference listed there and copy the count line's variance reason exactly.");
        }

        return Error.Problem(
            "InventoryAdjustments.CountVarianceMismatch",
            $"The adjustment lines do not match this closed inventory count ({countId}). {string.Join(" ", problems)}",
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
        "Lines generated from an inventory count cannot be edited manually.",
        new { adjustment_id = adjustmentId });

    public static Error CountVarianceLinesRequired(Guid countId) => Error.Problem(
        "InventoryAdjustments.CountVarianceLinesRequired",
        "A count variance adjustment must be created with lines: its lines must mirror the count's variance lines and cannot be added later.",
        new { count_id = countId });
}
