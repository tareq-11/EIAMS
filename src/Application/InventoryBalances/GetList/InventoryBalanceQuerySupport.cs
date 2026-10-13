using Application.Abstractions.Data;
using Application.Abstractions.Sorting;
using Application.Abstractions.Searching;
using Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Application.InventoryBalances.GetList;

/// <summary>
/// The single balance read model behind the list and the detail operation: scope restriction,
/// filtering, the low-stock projection, and stable ordering. Both handlers resolve scope the same
/// way and read through this projection, so a detail row can never differ from its list row.
///
/// The setting columns are projected raw and the D-INV-READ-01 low-stock table is evaluated in
/// <see cref="InventoryBalanceReadRow.ToResponse"/>. Balance, setting and quantity are still read in
/// a single database snapshot, and `decimal` keeps exact database semantics on both sides; keeping
/// the CASE out of the projection is what lets the sort translate, because ordering over a member of
/// a projected record is only translatable when that record holds plain column values.
///
/// D-INV-READ-01 also lists "active setting with a null minQuantity" as NotConfigured.
/// `WarehouseMaterialSetting.MinQuantity` is a non-nullable `decimal` on a NOT NULL column, so that
/// state is unreachable; the filter and the projection therefore treat a missing setting as the only
/// NotConfigured case. Making the null threshold real needs a domain and migration change.
/// </summary>
internal static class InventoryBalanceQuerySupport
{
    public static IQueryable<InventoryBalanceReadRow> Build(
        IApplicationDbContext context,
        bool hasEnterpriseAccess,
        Guid[] allowedWarehouseIds,
        Guid? warehouseId = null,
        Guid? materialId = null,
        string? search = null,
        Guid? balanceId = null,
        LowStockState? lowStockState = null)
    {
        string? normalizedSearch = SqlLikePattern.CreateContains(search, normalizeToUpper: true);

        IQueryable<InventoryBalanceReadRow> rows =
            from balance in context.InventoryBalances.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on balance.WarehouseId equals warehouse.Id
            join material in context.Materials.AsNoTracking() on balance.MaterialId equals material.Id
            join setting in context.WarehouseMaterialSettings.AsNoTracking()
                on new { balance.WarehouseId, balance.MaterialId }
                equals new { setting.WarehouseId, setting.MaterialId } into settings
            from setting in settings.DefaultIfEmpty()
            where hasEnterpriseAccess || allowedWarehouseIds.Contains(balance.WarehouseId)
            where balanceId == null || balance.Id == balanceId
            where warehouseId == null || balance.WarehouseId == warehouseId
            where materialId == null || balance.MaterialId == materialId
            where normalizedSearch == null ||
#pragma warning disable CA1304, CA1311 // Translated by EF Core to the database UPPER function.
                  EF.Functions.Like(warehouse.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(warehouse.Name.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(material.Code.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                  EF.Functions.Like(material.NameAr.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
            where lowStockState == null ||
                  lowStockState.Value == LowStockState.NotConfigured && setting == null ||
                  lowStockState.Value == LowStockState.Disabled &&
                      setting != null && setting.Status != Status.Active ||
                  lowStockState.Value == LowStockState.Low &&
                      setting != null && setting.Status == Status.Active &&
                      balance.Quantity <= setting.MinQuantity ||
                  lowStockState.Value == LowStockState.Sufficient &&
                      setting != null && setting.Status == Status.Active &&
                      balance.Quantity > setting.MinQuantity
            select new InventoryBalanceReadRow
            {
                Id = balance.Id,
                WarehouseId = balance.WarehouseId,
                WarehouseCode = warehouse.Code,
                WarehouseName = warehouse.Name,
                MaterialId = balance.MaterialId,
                MaterialCode = material.Code,
                MaterialNameAr = material.NameAr,
                Quantity = balance.Quantity,
                LastUpdatedUtc = balance.LastUpdatedUtc,
                RowVersion = balance.RowVersion,
                SettingStatus = (Status?)setting.Status,
                SettingMinQuantity = (decimal?)setting.MinQuantity
            };

        return rows;
    }

    /// <summary>
    /// Applies the contracted primary sort and then the fixed tie-break chain, omitting any field
    /// the primary sort already ordered so every page request sees one stable sequence.
    /// </summary>
    public static IQueryable<InventoryBalanceReadRow> Order(
        IQueryable<InventoryBalanceReadRow> rows,
        InventoryBalanceSortField? sortBy,
        SortDirection? sortDirection)
    {
        InventoryBalanceSortField primary = sortBy ?? InventoryBalanceSortField.WarehouseDisplayName;
        bool descending = sortDirection == SortDirection.Descending;

        IOrderedQueryable<InventoryBalanceReadRow> ordered = primary switch
        {
            InventoryBalanceSortField.MaterialDisplayName => descending
                ? rows.OrderByDescending(row => row.MaterialNameAr)
                : rows.OrderBy(row => row.MaterialNameAr),
            InventoryBalanceSortField.Quantity => descending
                ? rows.OrderByDescending(row => row.Quantity)
                : rows.OrderBy(row => row.Quantity),
            InventoryBalanceSortField.LastUpdated => descending
                ? rows.OrderByDescending(row => row.LastUpdatedUtc)
                : rows.OrderBy(row => row.LastUpdatedUtc),
            _ => descending
                ? rows.OrderByDescending(row => row.WarehouseName)
                : rows.OrderBy(row => row.WarehouseName)
        };

        return primary == InventoryBalanceSortField.WarehouseDisplayName
            ? ordered
                .ThenBy(row => row.MaterialNameAr)
                .ThenBy(row => row.Id)
            : ordered
                .ThenBy(row => row.WarehouseName)
                .ThenBy(row => row.MaterialNameAr)
                .ThenBy(row => row.Id);
    }
}

/// <remarks>
/// A member-init projection rather than a positional record: EF Core only substitutes a projection
/// member into an <c>ORDER BY</c> when the shape is built with an object initializer, so ordering by
/// <see cref="WarehouseName"/> stays server-side instead of failing translation.
/// </remarks>
internal sealed class InventoryBalanceReadRow
{
    public Guid Id { get; init; }

    public Guid WarehouseId { get; init; }

    public string WarehouseCode { get; init; } = string.Empty;

    public string WarehouseName { get; init; } = string.Empty;

    public Guid MaterialId { get; init; }

    public string MaterialCode { get; init; } = string.Empty;

    public string MaterialNameAr { get; init; } = string.Empty;

    public decimal Quantity { get; init; }

    public DateTime LastUpdatedUtc { get; init; }

    public int RowVersion { get; init; }

    public Status? SettingStatus { get; init; }

    public decimal? SettingMinQuantity { get; init; }

    public InventoryBalanceResponse ToResponse()
    {
        bool isActive = SettingStatus == Status.Active;

        LowStockState state;
        decimal? threshold = null;

        if (SettingMinQuantity is null)
        {
            // A missing setting and an active setting without a threshold are both NotConfigured.
            state = LowStockState.NotConfigured;
        }
        else if (!isActive)
        {
            state = LowStockState.Disabled;
        }
        else
        {
            // Equality alerts, so a quantity that has fallen to its configured minimum is Low.
            state = Quantity <= SettingMinQuantity ? LowStockState.Low : LowStockState.Sufficient;
            threshold = SettingMinQuantity;
        }

        return new InventoryBalanceResponse(
            Id,
            WarehouseId,
            WarehouseCode,
            WarehouseName,
            MaterialId,
            MaterialCode,
            MaterialNameAr,
            Quantity,
            LastUpdatedUtc,
            RowVersion,
            new LowStockProjectionResponse(state, threshold));
    }
}