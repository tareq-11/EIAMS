namespace Application.WarehouseDocuments.Create;

/// <summary>
/// Compatibility rollout switch for requiring idempotency on the generic document-create route.
/// Keep disabled until API consumers have shipped their key handling and malformed-header behavior.
/// </summary>
public sealed class WarehouseDocumentIdempotencyOptions
{
    public const string SectionName = "WarehouseDocuments:Idempotency";

    public bool RequireKey { get; set; }
}
