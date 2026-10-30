using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Filtering;
using Application.Abstractions.Messaging;
using Application.Abstractions.Sorting;
using Application.Reports.Assets;
using Application.Reports.CountAdjustments;
using Application.Reports.Documents;
using Application.Reports.Inventory;
using Application.StockMovements.GetList;
using Domain.Common;
using Domain.StockMovements;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Reports.Csv;

internal sealed class ExportInventoryReportCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReadOnlySnapshotTransaction snapshot)
    : IQueryHandler<ExportInventoryReportCsvQuery, CsvReportExportResult>
{
    public Task<Result<CsvReportExportResult>> Handle(ExportInventoryReportCsvQuery query, CancellationToken cancellationToken) =>
        snapshot.ExecuteAsync(async ct =>
        {
            bool canView = await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);
            if (!canView)
            {
                return Result.Failure<CsvReportExportResult>(ReportErrors.Forbidden);
            }

            WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);

            GetInventoryReportQuery sourceQuery = new(query.WarehouseId, query.MaterialId, query.Search, 1, 1);
            IQueryable<InventoryReportRow> source = GetInventoryReportQueryHandler.BuildSource(
                context, sourceQuery, access.HasEnterpriseAccess, access.WarehouseIds.ToArray());
            int total = await source.CountAsync(ct);
            if (total > CsvReportExportLimits.MaximumRows)
            {
                return CsvReportExportLimits.Exceeded(total);
            }

            List<InventoryReportRow> rows = await source.ToListAsync(ct);
            byte[] content = CsvDocumentBuilder.Build(
                ["MaterialId", "MaterialCode", "MaterialNameAr", "TotalQuantity", "WarehouseCount", "LastUpdatedUtc"],
                rows.Select(row => (IReadOnlyList<string?>)[
                    row.MaterialId.ToString("D"), row.MaterialCode, row.MaterialNameAr,
                    CsvDocumentBuilder.FormatInvariant(row.TotalQuantity), CsvDocumentBuilder.FormatInvariant(row.WarehouseCount),
                    CsvDocumentBuilder.FormatUtc(row.LastUpdatedUtc)]));
            return new CsvReportExportResult("inventory.csv", content, rows.Count);
        }, cancellationToken);
}

internal sealed class ExportAssetsReportCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReadOnlySnapshotTransaction snapshot)
    : IQueryHandler<ExportAssetsReportCsvQuery, CsvReportExportResult>
{
    public Task<Result<CsvReportExportResult>> Handle(ExportAssetsReportCsvQuery query, CancellationToken cancellationToken) =>
        snapshot.ExecuteAsync(async ct =>
        {
            bool canView = await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);
            if (!canView)
            {
                return Result.Failure<CsvReportExportResult>(ReportErrors.Forbidden);
            }

            WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);

            GetAssetsReportQuery sourceQuery = new(query.WarehouseId, query.Status, 1, 1);
            IQueryable<AssetsReportRow> source = GetAssetsReportQueryHandler.BuildSource(
                context, sourceQuery, access.HasEnterpriseAccess, access.WarehouseIds.ToArray());
            int total = await source.CountAsync(ct);
            if (total > CsvReportExportLimits.MaximumRows)
            {
                return CsvReportExportLimits.Exceeded(total);
            }

            List<AssetsReportRow> rows = await source.ToListAsync(ct);
            byte[] content = CsvDocumentBuilder.Build(
                ["WarehouseId", "WarehouseCode", "WarehouseName", "CurrentStatus", "AssetCount"],
                rows.Select(row => (IReadOnlyList<string?>)[
                    row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName, row.CurrentStatus,
                    CsvDocumentBuilder.FormatInvariant(row.AssetCount)]));
            return new CsvReportExportResult("assets.csv", content, rows.Count);
        }, cancellationToken);
}

internal sealed class ExportCountAdjustmentsReportCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReadOnlySnapshotTransaction snapshot)
    : IQueryHandler<ExportCountAdjustmentsReportCsvQuery, CsvReportExportResult>
{
    public Task<Result<CsvReportExportResult>> Handle(ExportCountAdjustmentsReportCsvQuery query, CancellationToken cancellationToken) =>
        snapshot.ExecuteAsync(async ct =>
        {
            bool canView = await scopeAuthorizationService.HasPermissionAsync(userContext.UserId, PermissionCodes.Reports.View, ct);
            if (!canView)
            {
                return Result.Failure<CsvReportExportResult>(ReportErrors.Forbidden);
            }

            WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);

            GetCountAdjustmentsReportQuery sourceQuery = new(query.WarehouseId, query.FromUtc, query.ToUtc, 1, 1);
            IQueryable<CountAdjustmentsReportRow> source = GetCountAdjustmentsReportQueryHandler.BuildSource(
                context, sourceQuery, access.HasEnterpriseAccess, access.WarehouseIds.ToArray());
            int total = await source.CountAsync(ct);
            if (total > CsvReportExportLimits.MaximumRows)
            {
                return CsvReportExportLimits.Exceeded(total);
            }

            List<CountAdjustmentsReportRow> rows = await source.ToListAsync(ct);
            byte[] content = CsvDocumentBuilder.Build(
                ["WarehouseId", "WarehouseCode", "WarehouseName", "CountCount", "ClosedCountCount", "VarianceLineCount", "NetVariance", "AdjustmentCount", "PostedAdjustmentCount", "AdjustmentDifference"],
                rows.Select(row => (IReadOnlyList<string?>)[
                    row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName,
                    CsvDocumentBuilder.FormatInvariant(row.CountCount), CsvDocumentBuilder.FormatInvariant(row.ClosedCountCount),
                    CsvDocumentBuilder.FormatInvariant(row.VarianceLineCount), CsvDocumentBuilder.FormatInvariant(row.NetVariance),
                    CsvDocumentBuilder.FormatInvariant(row.AdjustmentCount), CsvDocumentBuilder.FormatInvariant(row.PostedAdjustmentCount),
                    CsvDocumentBuilder.FormatInvariant(row.AdjustmentDifference)]));
            return new CsvReportExportResult("count-adjustments.csv", content, rows.Count);
        }, cancellationToken);
}

internal sealed class ExportDocumentsReportCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReadOnlySnapshotTransaction snapshot)
    : IQueryHandler<ExportDocumentsReportCsvQuery, CsvReportExportResult>
{
    public Task<Result<CsvReportExportResult>> Handle(ExportDocumentsReportCsvQuery query, CancellationToken cancellationToken) =>
        snapshot.ExecuteAsync(async ct =>
        {
            bool canView = await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);
            if (!canView)
            {
                return Result.Failure<CsvReportExportResult>(ReportErrors.Forbidden);
            }

            WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                userContext.UserId, PermissionCodes.Reports.View, ct);

            GetDocumentsReportQuery sourceQuery = new(query.WarehouseId, query.DocumentType, query.Status, query.FromUtc, query.ToUtc, 1, 1);
            IQueryable<DocumentsReportRow> source = GetDocumentsReportQueryHandler.BuildSource(
                context, sourceQuery, access.HasEnterpriseAccess, access.WarehouseIds.ToArray());
            int total = await source.CountAsync(ct);
            if (total > CsvReportExportLimits.MaximumRows)
            {
                return CsvReportExportLimits.Exceeded(total);
            }

            List<DocumentsReportRow> rows = await source.ToListAsync(ct);
            byte[] content = CsvDocumentBuilder.Build(
                ["WarehouseId", "WarehouseCode", "WarehouseName", "DocumentType", "DocumentStatus", "DocumentCount", "LatestCreatedAtUtc", "LatestPostedAtUtc"],
                rows.Select(row => (IReadOnlyList<string?>)[
                    row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName, row.DocumentType, row.DocumentStatus,
                    CsvDocumentBuilder.FormatInvariant(row.DocumentCount), CsvDocumentBuilder.FormatUtc(row.LatestCreatedAtUtc),
                    CsvDocumentBuilder.FormatUtc(row.LatestPostedAtUtc)]));
            return new CsvReportExportResult("documents.csv", content, rows.Count);
        }, cancellationToken);
}

internal sealed class ExportStockMovementsCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IReadOnlySnapshotTransaction snapshot)
    : IQueryHandler<ExportStockMovementsCsvQuery, CsvReportExportResult>
{
    public Task<Result<CsvReportExportResult>> Handle(ExportStockMovementsCsvQuery query, CancellationToken cancellationToken) =>
        snapshot.ExecuteAsync(async ct =>
        {
            bool canView = await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Inventory.View, ct);
            if (!canView)
            {
                return Result.Failure<CsvReportExportResult>(StockMovementErrors.Forbidden);
            }

            WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
                userContext.UserId, PermissionCodes.Inventory.View, ct);

            IQueryable<StockMovementReadRow> source = StockMovementQuerySupport.Build(
                context,
                access.HasEnterpriseAccess,
                access.WarehouseIds.ToArray(),
                query.WarehouseId,
                query.MaterialId,
                query.DocumentId,
                query.MovementType,
                query.FromUtc,
                query.ToUtc,
                query.Search,
                sortBy: query.SortBy,
                sortDirection: query.SortDirection);
            int total = await source.CountAsync(ct);
            if (total > CsvReportExportLimits.MaximumRows)
            {
                return CsvReportExportLimits.Exceeded(total);
            }

            List<StockMovementReadRow> rows = await source.ToListAsync(ct);
            byte[] content = CsvDocumentBuilder.Build(
                ["Id", "WarehouseId", "WarehouseCode", "WarehouseName", "MaterialId", "MaterialCode", "MaterialNameAr", "DocumentId", "DocumentReferenceNumber", "LineId", "MovementType", "QuantityDelta", "PostedAtUtc", "PostedBy"],
                rows.Select(row => (IReadOnlyList<string?>)[
                    row.Id.ToString("D"), row.WarehouseId.ToString("D"), row.WarehouseCode, row.WarehouseName,
                    row.MaterialId.ToString("D"), row.MaterialCode, row.MaterialNameAr, row.DocumentId.ToString("D"),
                    row.DocumentReferenceNumber, row.LineId.ToString("D"), row.MovementType,
                    CsvDocumentBuilder.FormatInvariant(row.QuantityDelta), CsvDocumentBuilder.FormatUtc(row.PostedAtUtc),
                    row.PostedBy.ToString("D")]));
            return new CsvReportExportResult("inventory-movements.csv", content, rows.Count);
        }, cancellationToken);
}

public static class CsvReportExportLimits
{
    public const int MaximumRows = 10_000;

    public static Result<CsvReportExportResult> Exceeded(int total) => Result.Failure<CsvReportExportResult>(
        Error.Problem(
            "Reports.ExportRowLimitExceeded",
            "The filtered result exceeds the maximum CSV export row count.",
            new { limit = MaximumRows, totalRows = total }));
}

public sealed class ExportInventoryReportCsvQueryValidator : AbstractValidator<ExportInventoryReportCsvQuery>
{
    public ExportInventoryReportCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query.MaterialId).NotEqual(Guid.Empty).When(query => query.MaterialId.HasValue);
        RuleFor(query => query.Search).MaximumLength(200);
    }
}

public sealed class ExportAssetsReportCsvQueryValidator : AbstractValidator<ExportAssetsReportCsvQuery>
{
    public ExportAssetsReportCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query.Status).IsInEnum().When(query => query.Status.HasValue);
    }
}

public sealed class ExportCountAdjustmentsReportCsvQueryValidator : AbstractValidator<ExportCountAdjustmentsReportCsvQuery>
{
    public ExportCountAdjustmentsReportCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query).Must(query => DateRangeLimits.IsValid(query.FromUtc, query.ToUtc));
    }
}

public sealed class ExportDocumentsReportCsvQueryValidator : AbstractValidator<ExportDocumentsReportCsvQuery>
{
    public ExportDocumentsReportCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query.DocumentType).IsInEnum().When(query => query.DocumentType.HasValue);
        RuleFor(query => query.Status).IsInEnum().When(query => query.Status.HasValue);
        RuleFor(query => query).Must(query => DateRangeLimits.IsValid(query.FromUtc, query.ToUtc));
    }
}

public sealed class ExportStockMovementsCsvQueryValidator : AbstractValidator<ExportStockMovementsCsvQuery>
{
    public ExportStockMovementsCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query.MaterialId).NotEqual(Guid.Empty).When(query => query.MaterialId.HasValue);
        RuleFor(query => query.DocumentId).NotEqual(Guid.Empty).When(query => query.DocumentId.HasValue);
        RuleFor(query => query.MovementType).IsInEnum().When(query => query.MovementType.HasValue);
        RuleFor(query => query.SortBy).IsInEnum().When(query => query.SortBy.HasValue);
        RuleFor(query => query.SortDirection).IsInEnum().When(query => query.SortDirection.HasValue);
        RuleFor(query => query.Search).MaximumLength(200);
        RuleFor(query => query).Must(query => DateRangeLimits.IsValid(query.FromUtc, query.ToUtc));
    }
}
