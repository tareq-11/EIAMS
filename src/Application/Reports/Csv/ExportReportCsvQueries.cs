using Application.Abstractions.Messaging;
using Application.Abstractions.Sorting;
using Application.StockMovements.GetList;
using Domain.Common;

namespace Application.Reports.Csv;

public sealed record ExportInventoryReportCsvQuery(Guid? WarehouseId, Guid? MaterialId, string? Search)
    : IQuery<CsvReportExportResult>;

public sealed record ExportAssetsReportCsvQuery(Guid? WarehouseId, AssetCurrentStatus? Status)
    : IQuery<CsvReportExportResult>;

public sealed record ExportCountAdjustmentsReportCsvQuery(
    Guid? WarehouseId,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc)
    : IQuery<CsvReportExportResult>;

public sealed record ExportDocumentsReportCsvQuery(
    Guid? WarehouseId,
    DocumentType? DocumentType,
    DocumentStatus? Status,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc)
    : IQuery<CsvReportExportResult>;

public sealed record ExportStockMovementsCsvQuery(
    Guid? WarehouseId,
    Guid? MaterialId,
    Guid? DocumentId,
    MovementType? MovementType,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    string? Search,
    StockMovementSortField? SortBy,
    SortDirection? SortDirection)
    : IQuery<CsvReportExportResult>;
