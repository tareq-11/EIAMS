namespace Application.WarehouseDocuments.Create;

/// <summary>
/// Compatibility rollout switch for requiring idempotency on the generic document-create route.
/// Keep disabled until API consumers have shipped their key handling and malformed-header behavior.
/// Also gates inventory-adjustment.create-from-count (count-to-adjustment creation)
/// and the warehouse-document lifecycle actions warehouse-document.submit,
/// warehouse-document.return-to-draft, warehouse-document.reject and
/// warehouse-document.cancel.
/// </summary>
public sealed class WarehouseDocumentIdempotencyOptions
{
    public const string SectionName = "WarehouseDocuments:Idempotency";

    public bool RequireKey { get; set; }
}
