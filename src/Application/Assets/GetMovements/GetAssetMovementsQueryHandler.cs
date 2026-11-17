using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.Assets;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Assets.GetMovements;

internal sealed class GetAssetMovementsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetAssetMovementsQuery, PagedResult<AssetMovementResponse>>
{
    public async Task<Result<PagedResult<AssetMovementResponse>>> Handle(
        GetAssetMovementsQuery query,
        CancellationToken cancellationToken)
    {
        Guid? warehouseId = await context.Assets.AsNoTracking()
            .Where(asset => asset.Id == query.AssetId)
            .Select(asset => asset.WarehouseId)
            .SingleOrDefaultAsync(cancellationToken);
        if (!warehouseId.HasValue || !await scopeAuthorizationService.HasPermissionInScopeAsync(
                userContext.UserId,
                PermissionCodes.Assets.View,
                ScopeType.Warehouse,
                warehouseId.Value,
                cancellationToken))
        {
            return Result.Failure<PagedResult<AssetMovementResponse>>(AssetErrors.NotFound(query.AssetId));
        }

        var source =
            from movement in context.AssetMovementHistories.AsNoTracking()
            join document in context.WarehouseDocuments.AsNoTracking() on movement.DocumentId equals document.Id
            where movement.AssetId == query.AssetId
            orderby movement.MovedAtUtc descending, movement.Id descending
            select new
            {
                movement.Id,
                movement.AssetId,
                movement.DocumentId,
                DocumentWarehouseId = document.WarehouseId,
                document.SystemReferenceNumber,
                DocumentType = document.DocumentType.ToString(),
                MovementType = movement.MovementType.ToString(),
                movement.MovedAtUtc
            };
        int totalItems = await source.CountAsync(cancellationToken);
        int offset = checked((query.Page - 1) * query.PageSize);
        var page = await source.Skip(offset).Take(query.PageSize)
            .ToListAsync(cancellationToken);
        var visibleDocumentIds = new HashSet<Guid>();
        bool canReadDocuments = await scopeAuthorizationService.HasPermissionAsync(
            userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken);
        foreach (Guid documentWarehouseId in page.Select(item => item.DocumentWarehouseId).Distinct())
        {
            if (canReadDocuments && await scopeAuthorizationService.CanAccessWarehouseAsync(
                    userContext.UserId, documentWarehouseId, cancellationToken))
            {
                visibleDocumentIds.UnionWith(page
                    .Where(item => item.DocumentWarehouseId == documentWarehouseId)
                    .Select(item => item.DocumentId));
            }
        }

        var items = page.Select(item => visibleDocumentIds.Contains(item.DocumentId)
            ? new AssetMovementResponse(
                item.Id, item.AssetId, item.DocumentId, item.SystemReferenceNumber,
                item.DocumentType, item.MovementType, item.MovedAtUtc)
            : new AssetMovementResponse(
                item.Id, item.AssetId, null, null, null, item.MovementType, item.MovedAtUtc)).ToList();
        return new PagedResult<AssetMovementResponse>(items, query.Page, query.PageSize, totalItems);
    }
}
