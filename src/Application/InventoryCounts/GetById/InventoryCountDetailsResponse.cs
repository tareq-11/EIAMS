using System.Text.Json.Serialization;
using Domain.Common;

namespace Application.InventoryCounts.GetById;

public sealed record InventoryCountSummaryResponse(
    int TotalLines,
    int CountedLines,
    int VarianceLines,
    decimal TotalAbsoluteDifference);

/// <summary>
/// B3: NotRequired when no count line carries a non-zero difference; Pending when there are
/// non-zero differences and no adjustment document exists for the count yet; Settled when one
/// exists. adjustmentId is the adjustment's id (the warehouse_document id it points at, per the
/// existing FK) and adjustmentStatus is the adjustment's own lifecycle status; both are null
/// while the settlement is NotRequired or Pending.
/// </summary>
public enum CountSettlementStatus
{
    NotRequired,
    Pending,
    Settled
}

// Enum strings on the settlement object follow the same Results.Ok rule as the list endpoints.
public sealed record InventoryCountSettlementResponse(
    [property: JsonConverter(typeof(JsonStringEnumConverter<CountSettlementStatus>))] CountSettlementStatus Status,
    Guid? AdjustmentId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryAdjustmentStatus>))] InventoryAdjustmentStatus? AdjustmentStatus);

// Enum strings in the details payload: the endpoint answers through Results.Ok, which uses the
// minimal-API JsonOptions (the global MVC enum-string converter does not apply there).
public sealed record InventoryCountDetailsResponse(
    Guid Id, Guid WarehouseId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountType>))] InventoryCountType CountType,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountScopeType>))] InventoryCountScopeType ScopeType,
    Guid? MaterialDomainId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<FreezePolicy>))] FreezePolicy FreezePolicy,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountStatus>))] InventoryCountStatus Status,
    int RowVersion,
    DateTime PlannedAtUtc, DateTime? StartedAtUtc, DateTime? CompletedAtUtc, DateTime? ClosedAtUtc,
    DateTime? AbortedAtUtc,
    InventoryCountSummaryResponse Summary,
    InventoryCountSettlementResponse Settlement);
