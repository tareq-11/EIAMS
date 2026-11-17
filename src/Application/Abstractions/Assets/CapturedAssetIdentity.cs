namespace Application.Abstractions.Assets;

/// <summary>
/// One unit's draft-time identity, as posting reads it. <see cref="AssetNumber"/> is the
/// user-entered institutional number or null when the caller asked the system to generate one.
/// </summary>
public sealed record CapturedAssetIdentity(
    Guid DocumentLineId,
    int UnitIndex,
    string? AssetNumber,
    string? SerialNumber);