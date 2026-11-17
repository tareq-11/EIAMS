using SharedKernel;

namespace Domain.DocumentLines;

/// <summary>
/// The per-unit identity captured while an asset line is still a draft, one row per physical unit.
/// <para>
/// This is deliberately not an <c>Asset</c>: nothing exists as an asset until the owning document is
/// posted, so a draft can be edited freely. Posting reads these rows and creates one
/// <c>Asset.CreateReceived</c> per <see cref="UnitIndex"/>, taking <see cref="AssetNumber"/> as the
/// user-entered institutional number when present and generating one otherwise.
/// </para>
/// <para>
/// A null <see cref="AssetNumber"/> is a recorded decision ("generate at post"), never a missing
/// value: a blank submitted number is normalized to null by <see cref="Create"/>.
/// </para>
/// </summary>
public sealed class DocumentLineAssetInput : Entity, IAuditableEntity
{
    /// <summary>Matches <c>Asset.AssetNumber</c>, which is what this value becomes at post.</summary>
    public const int MaxAssetNumberLength = 100;

    /// <summary>Matches <c>Asset.SerialNumber</c>, which is what this value becomes at post.</summary>
    public const int MaxSerialNumberLength = 200;

    private DocumentLineAssetInput() { }

    public Guid DocumentId { get; private set; }

    public Guid DocumentLineId { get; private set; }

    /// <summary>Zero-based position of this unit within the owning line's base quantity.</summary>
    public int UnitIndex { get; private set; }

    public string? AssetNumber { get; private set; }
    public string? SerialNumber { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }

    public static Result<DocumentLineAssetInput> Create(
        Guid id,
        Guid documentId,
        Guid documentLineId,
        int unitIndex,
        string? assetNumber,
        string? serialNumber)
    {
        if (id == Guid.Empty || documentId == Guid.Empty || documentLineId == Guid.Empty)
        {
            return Result.Failure<DocumentLineAssetInput>(DocumentLineAssetInputErrors.IdentityRequired);
        }

        if (unitIndex < 0)
        {
            return Result.Failure<DocumentLineAssetInput>(
                DocumentLineAssetInputErrors.UnitIndexInvalid(documentLineId, unitIndex));
        }

        string? normalizedAssetNumber = Normalize(assetNumber);

        if (normalizedAssetNumber?.Length > MaxAssetNumberLength)
        {
            return Result.Failure<DocumentLineAssetInput>(
                DocumentLineAssetInputErrors.AssetNumberTooLong(documentLineId, unitIndex, MaxAssetNumberLength));
        }

        string? normalizedSerialNumber = Normalize(serialNumber);

        if (normalizedSerialNumber?.Length > MaxSerialNumberLength)
        {
            return Result.Failure<DocumentLineAssetInput>(
                DocumentLineAssetInputErrors.SerialNumberTooLong(documentLineId, unitIndex, MaxSerialNumberLength));
        }

        var input = new DocumentLineAssetInput
        {
            Id = id,
            DocumentId = documentId,
            DocumentLineId = documentLineId,
            UnitIndex = unitIndex,
            AssetNumber = normalizedAssetNumber,
            SerialNumber = normalizedSerialNumber
        };

        return input;
    }

    private static string? Normalize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();

        return trimmed.Length == 0 ? null : trimmed;
    }
}