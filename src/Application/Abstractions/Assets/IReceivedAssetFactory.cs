using Domain.Assets;
using Domain.DocumentLines;
using SharedKernel;

namespace Application.Abstractions.Assets;

/// <summary>Creates, but does not persist, one Asset for each base unit of an asset line.</summary>
public interface IReceivedAssetFactory
{
    /// <param name="capturedIdentities">
    /// The line's draft-time per-unit identities, ordered by unit index. Empty means the line
    /// captured none (it was authored one line at a time rather than through complete-draft), in
    /// which case every unit gets a generated number and no serial number.
    /// </param>
    Result<IReadOnlyList<Asset>> CreateForLine(
        DocumentLine line,
        Guid warehouseId,
        DateTime postedAtUtc,
        IReadOnlyList<CapturedAssetIdentity>? capturedIdentities = null);
}