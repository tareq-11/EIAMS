using System.Text.Json.Serialization;
using Application.Abstractions.Messaging;
using Domain.Common;

namespace Application.InventoryCounts.GetFreezeStatus;

public sealed record GetInventoryFreezeStatusQuery(Guid WarehouseId)
    : IQuery<InventoryFreezeStatusResponse>;

public sealed record ActiveInventoryFreezeResponse(
    Guid CountId,
    // The freeze policy is a contract value, not a number: the client matches it against the
    // canonical SoftFreeze | HardFreeze | NoFreeze vocabulary.
    [property: JsonConverter(typeof(JsonStringEnumConverter<FreezePolicy>))] FreezePolicy FreezePolicy);

public sealed record InventoryFreezeStatusResponse(
    Guid WarehouseId,
    bool IsPostingBlocked,
    bool IsProvisional,
    bool HasSoftFreezeWarning,
    IReadOnlyList<ActiveInventoryFreezeResponse> ActiveCounts);
