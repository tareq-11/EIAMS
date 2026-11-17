namespace Application.WarehouseDocuments.GetPolicy;

public sealed record WarehouseDocumentPolicyResponse(
    Guid DocumentId,
    string Status,
    int RowVersion,
    DateTime EvaluatedAtUtc,
    bool SignedOriginalSatisfied,
    SignedOriginalAttachmentResponse? SatisfyingSignedOriginal,
    long MaxSizeBytes,
    IReadOnlyList<string> AllowedContentTypes,
    IReadOnlyList<DocumentActionAvailabilityResponse> Actions,
    IReadOnlyList<DocumentPolicyBlockerResponse> Blockers,
    IReadOnlyList<DocumentPolicyAdvisoryResponse> Warnings);

/// <summary>
/// Identity and metadata of the active SignedOriginal attachment that satisfies the posting gate
/// (decision D-ATT-01). Deliberately never carries the stored file bytes - only the addressable
/// attachment identity and its immutable metadata.
/// </summary>
public sealed record SignedOriginalAttachmentResponse(
    Guid AttachmentId,
    string Filename,
    string MimeType,
    long Size,
    DateTime UploadedAtUtc,
    Guid UploadedBy,
    string Checksum);

public sealed record DocumentActionAvailabilityResponse(
    string Action,
    bool Allowed,
    bool ConfirmationRequired,
    bool ReasonRequired,
    string Presentation,
    string? ReasonCode,
    string? Reason);

public sealed record DocumentPolicyBlockerResponse(string Action, string Code, string Message);

public sealed record DocumentPolicyAdvisoryResponse(
    string Code,
    string Message,
    Guid? CountId,
    Guid? WarehouseId);
