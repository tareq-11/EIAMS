using SharedKernel;

namespace Application.Warehouses.GetInitializationState;

/// <summary>
/// Wire projection of the explicit <see cref="Domain.WarehouseDocuments.WarehouseInitializationState"/>
/// row (D-OPEN-02, PRD §6.2, §6.4, §6.10, §6.12).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Status"/> is one of:
/// </para>
/// <list type="bullet">
///   <item><description><c>NotInitialized</c> — no <c>WarehouseInitializationState</c> row
///     exists for the warehouse and no Opening stock movement has been recorded.</description></item>
///   <item><description><c>Initialized</c> — initialization completed with positive
///     Opening stock movements; <see cref="SourceDocumentId"/>, <see cref="AsOfDate"/>,
///     <see cref="InitializedAtUtc"/>, <see cref="InitializedBy"/> are populated;
///     <see cref="IsZeroStock"/> is false.</description></item>
///   <item><description><c>ZeroStock</c> — initialization completed via the explicit
///     zero-stock path; <see cref="SourceDocumentId"/> is null; <see cref="IsZeroStock"/>
///     is true.</description></item>
///   <item><description><c>Reversed</c> — a prior initialization was reversed; the
///     <see cref="SourceDocumentId"/> and <see cref="AsOfDate"/> remain for audit but
///     re-initialization is not permitted by the default policy.</description></item>
/// </list>
/// </remarks>
public sealed class WarehouseInitializationStateResponse
{
    public Guid WarehouseId { get; init; }
    public string Status { get; init; } = "NotInitialized";
    public Guid? SourceDocumentId { get; init; }
    public DateOnly? AsOfDate { get; init; }
    public bool IsZeroStock { get; init; }
    public DateTime? InitializedAtUtc { get; init; }
    public Guid? InitializedBy { get; init; }
    public DateTime? ReversedAtUtc { get; init; }
    public Guid? ReversedBy { get; init; }
}

public static class WarehouseInitializationStateStatuses
{
    public const string NotInitialized = "NotInitialized";
    public const string Initialized = "Initialized";
    public const string ZeroStock = "ZeroStock";
    public const string Reversed = "Reversed";
}
