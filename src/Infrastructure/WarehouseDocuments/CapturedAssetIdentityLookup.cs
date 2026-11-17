using Application.Abstractions.Assets;
using Application.Abstractions.Posting;

namespace Infrastructure.WarehouseDocuments;

/// <summary>
/// Narrows a posting context's captured identities to one document line. The coordinator reads
/// them already ordered by (line, unit index), so the filter preserves the unit order the asset
/// factory expects.
/// </summary>
internal static class CapturedAssetIdentityLookup
{
    private static readonly CapturedAssetIdentity[] None = [];

    public static IReadOnlyList<CapturedAssetIdentity> For(DocumentPostingContext context, Guid documentLineId) =>
        context.CapturedAssetIdentities is null
            ? None
            : context.CapturedAssetIdentities
                .Where(identity => identity.DocumentLineId == documentLineId)
                .ToArray();
}