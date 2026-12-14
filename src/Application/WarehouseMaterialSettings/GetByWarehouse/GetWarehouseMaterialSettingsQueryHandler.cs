using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Domain.Common;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseMaterialSettings.GetByWarehouse;

internal sealed class GetWarehouseMaterialSettingsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetWarehouseMaterialSettingsQuery, PagedResult<WarehouseMaterialSettingResponse>>
{
    public async Task<Result<PagedResult<WarehouseMaterialSettingResponse>>> Handle(
        GetWarehouseMaterialSettingsQuery query,
        CancellationToken cancellationToken)
    {
        if (!await context.Warehouses.AnyAsync(w => w.Id == query.WarehouseId, cancellationToken))
        {
            return Result.Failure<PagedResult<WarehouseMaterialSettingResponse>>(
                WarehouseErrors.NotFound(query.WarehouseId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Warehouses.View,
            ScopeType.Warehouse,
            query.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<PagedResult<WarehouseMaterialSettingResponse>>(
                WarehouseErrors.NotFound(query.WarehouseId));
        }

        string? search = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        PagedResult<WarehouseMaterialSettingResponse> settings = await (
                from setting in context.WarehouseMaterialSettings
                where setting.WarehouseId == query.WarehouseId
                join material in context.Materials
                    on setting.MaterialId equals material.Id
#pragma warning disable CA1304, CA1311 // Translated by EF Core into SQL UPPER (same pattern as GetMaterialsQueryHandler).
                where search == null ||
                    EF.Functions.Like(material.NameAr.ToUpper(), search, SqlLikePattern.EscapeCharacter) ||
                    EF.Functions.Like(material.Code.ToUpper(), search, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
                where query.IsActive == null ||
                    setting.Status == Status.Active == query.IsActive.Value
                select new WarehouseMaterialSettingResponse
                {
                    Id = setting.Id,
                    WarehouseId = setting.WarehouseId,
                    MaterialId = setting.MaterialId,
                    MaterialCode = material.Code,
                    MaterialNameAr = material.NameAr,
                    MinQuantity = setting.MinQuantity,
                    MaxQuantity = setting.MaxQuantity,
                    Status = setting.Status.ToString()
                })
            .OrderBy(s => s.MaterialCode)
            .ThenBy(s => s.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return settings;
    }
}
