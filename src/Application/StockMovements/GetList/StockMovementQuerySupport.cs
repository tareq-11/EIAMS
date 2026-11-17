using Application.Abstractions.Data;
using Application.Abstractions.Searching;
using Application.Abstractions.Sorting;
using Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Application.StockMovements.GetList;

internal static class StockMovementQuerySupport
{
    public static IQueryable<StockMovementReadRow> Build(
        IApplicationDbContext context,
        bool hasEnterpriseAccess,
        Guid[] allowedWarehouseIds,
        Guid? warehouseId = null,
        Guid? materialId = null,
        Guid? documentId = null,
        MovementType? movementType = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? search = null,
        Guid? movementId = null,
        StockMovementSortField? sortBy = null,
        SortDirection? sortDirection = null)
    {
        string? normalizedSearch = SqlLikePattern.CreateContains(search, normalizeToUpper: true);
        DateTime? fromDate = fromUtc?.UtcDateTime;
        DateTime? toDate = toUtc?.UtcDateTime;

        IQueryable<StockMovementReadRow> source =
            from movement in context.StockMovements.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on movement.WarehouseId equals warehouse.Id
            join material in context.Materials.AsNoTracking() on movement.MaterialId equals material.Id
            join document in context.WarehouseDocuments.AsNoTracking() on movement.DocumentId equals document.Id
            where hasEnterpriseAccess || allowedWarehouseIds.Contains(movement.WarehouseId)
            where movementId == null || movement.Id == movementId
            where warehouseId == null || movement.WarehouseId == warehouseId
            where materialId == null || movement.MaterialId == materialId
            where documentId == null || movement.DocumentId == documentId
            where movementType == null || movement.MovementType == movementType
            where fromDate == null || movement.PostedAtUtc >= fromDate
            where toDate == null || movement.PostedAtUtc < toDate
            where normalizedSearch == null ||
#pragma warning disable CA1304, CA1311 // Translated by EF Core to the database UPPER function.
                  EF.Functions.Like(warehouse.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(warehouse.Name.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(material.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(material.NameAr.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(document.SystemReferenceNumber.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
            select new StockMovementReadRow
            {
                Id = movement.Id,
                WarehouseId = movement.WarehouseId,
                WarehouseCode = warehouse.Code,
                WarehouseName = warehouse.Name,
                MaterialId = movement.MaterialId,
                MaterialCode = material.Code,
                MaterialNameAr = material.NameAr,
                DocumentId = movement.DocumentId,
                DocumentReferenceNumber = document.SystemReferenceNumber,
                LineId = movement.LineId,
                MovementType = movement.MovementType.ToString(),
                QuantityDelta = movement.QuantityDelta,
                PostedAtUtc = movement.PostedAtUtc,
                PostedBy = movement.PostedBy
            };

        return ApplySort(source, sortBy, sortDirection);
    }

    private static IQueryable<StockMovementReadRow> ApplySort(
        IQueryable<StockMovementReadRow> source,
        StockMovementSortField? sortBy,
        SortDirection? sortDirection)
    {
        StockMovementSortField field = sortBy ?? StockMovementSortField.PostedAt;

        // D-INV-READ-01: an ascending postedAt keeps its own tie-break ascending instead of
        // taking the descending postedAt/movementId tail every other primary sort ends with.
        if (field == StockMovementSortField.PostedAt)
        {
            return sortDirection == SortDirection.Ascending
                ? source
                    .OrderBy(movement => movement.PostedAtUtc)
                    .ThenBy(movement => movement.Id)
                : source
                    .OrderByDescending(movement => movement.PostedAtUtc)
                    .ThenByDescending(movement => movement.Id);
        }

        bool ascending = sortDirection != SortDirection.Descending;
        IOrderedQueryable<StockMovementReadRow> ordered = field switch
        {
            StockMovementSortField.WarehouseDisplayName => ascending
                ? source.OrderBy(movement => movement.WarehouseName)
                : source.OrderByDescending(movement => movement.WarehouseName),
            StockMovementSortField.MaterialDisplayName => ascending
                ? source.OrderBy(movement => movement.MaterialNameAr)
                : source.OrderByDescending(movement => movement.MaterialNameAr),
            StockMovementSortField.MovementType => ascending
                ? source.OrderBy(movement => movement.MovementType)
                : source.OrderByDescending(movement => movement.MovementType),
            _ => ascending
                ? source.OrderBy(movement => movement.QuantityDelta)
                : source.OrderByDescending(movement => movement.QuantityDelta)
        };

        return ordered
            .ThenByDescending(movement => movement.PostedAtUtc)
            .ThenByDescending(movement => movement.Id);
    }
}
/// <remarks>
/// A member-init projection rather than a positional record: EF Core only substitutes a projection
/// member into an `ORDER BY` when the shape is built with an object initializer, so ordering by
/// `PostedAtUtc` stays server-side instead of failing translation.
/// </remarks>
internal sealed class StockMovementReadRow
{
    public Guid Id { get; init; }

    public Guid WarehouseId { get; init; }

    public string WarehouseCode { get; init; } = string.Empty;

    public string WarehouseName { get; init; } = string.Empty;

    public Guid MaterialId { get; init; }

    public string MaterialCode { get; init; } = string.Empty;

    public string MaterialNameAr { get; init; } = string.Empty;

    public Guid DocumentId { get; init; }

    public string DocumentReferenceNumber { get; init; } = string.Empty;

    public Guid LineId { get; init; }

    public string MovementType { get; init; } = string.Empty;

    public decimal QuantityDelta { get; init; }

    public DateTime PostedAtUtc { get; init; }

    public Guid PostedBy { get; init; }

    public StockMovementResponse ToResponse() => new(
        Id,
        WarehouseId,
        WarehouseCode,
        WarehouseName,
        MaterialId,
        MaterialCode,
        MaterialNameAr,
        DocumentId,
        DocumentReferenceNumber,
        LineId,
        MovementType,
        QuantityDelta,
        PostedAtUtc,
        PostedBy);
}