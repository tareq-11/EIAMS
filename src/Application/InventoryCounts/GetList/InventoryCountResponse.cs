using System.Text.Json.Serialization;
using Domain.Common;

namespace Application.InventoryCounts.GetList;

// The enum properties are annotated explicitly because the list endpoints answer through
// Results.Ok, which uses the minimal-API JsonOptions (the global MVC enum-string converter does
// not apply there) - the frozen count contract requires PascalCase enum strings in every payload.
public sealed record InventoryCountResponse(
    Guid Id,
    Guid WarehouseId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountType>))] InventoryCountType CountType,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountScopeType>))] InventoryCountScopeType ScopeType,
    [property: JsonConverter(typeof(JsonStringEnumConverter<FreezePolicy>))] FreezePolicy FreezePolicy,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InventoryCountStatus>))] InventoryCountStatus Status,
    int RowVersion,
    DateTime PlannedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? ClosedAtUtc,
    DateTime? AbortedAtUtc);
