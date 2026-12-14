using System.Text.Json.Serialization;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.Reconciliation;
using Application.Reports.Csv;

namespace Application.InventoryBalances.GetMismatches;

public sealed record GetInventoryBalanceMismatchesQuery(
    Guid? WarehouseId,
    Guid? MaterialId,
    int Page,
    int PageSize) : IQuery<InventoryBalanceMismatchPageResponse>;

public sealed record InventoryBalanceMismatchPageResponse(
    IReadOnlyList<InventoryBalanceMismatchResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    InventoryBalanceReconciliationSummary Summary);

public sealed record InventoryBalanceMismatchResponse(
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid MaterialId,
    string MaterialCode,
    string MaterialNameAr,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    InventoryBalanceMismatchKind Kind,
    Guid? BalanceId,
    decimal? CachedQuantity,
    decimal LedgerQuantity,
    decimal Difference,
    long MovementCount,
    int? BalanceRowVersion,
    DateTime? LastMovementPostedAtUtc);

public sealed record ExportInventoryBalanceMismatchesCsvQuery(
    Guid? WarehouseId,
    Guid? MaterialId) : IQuery<CsvReportExportResult>;
