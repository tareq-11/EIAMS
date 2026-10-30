using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Domain.Assets;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Custodies.GetTimeline;

internal sealed class GetAssetCustodyTimelineQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetAssetCustodyTimelineQuery, PagedResult<AssetCustodyTimelineResponse>>
{
    public async Task<Result<PagedResult<AssetCustodyTimelineResponse>>> Handle(
        GetAssetCustodyTimelineQuery query,
        CancellationToken cancellationToken)
    {
        Guid? warehouseId = await context.Assets.AsNoTracking()
            .Where(item => item.Id == query.AssetId)
            .Select(item => item.WarehouseId)
            .SingleOrDefaultAsync(cancellationToken);

        if (warehouseId is null)
        {
            return Result.Failure<PagedResult<AssetCustodyTimelineResponse>>(
                AssetErrors.NotFound(query.AssetId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Custodies.View,
            ScopeType.Warehouse,
            warehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<PagedResult<AssetCustodyTimelineResponse>>(
                AssetErrors.NotFound(query.AssetId));
        }

        var page = await (
                from item in context.Custodies.AsNoTracking()
                join issue in context.WarehouseDocuments.AsNoTracking() on item.IssueDocumentId equals issue.Id
                join returnedDocument in context.WarehouseDocuments.AsNoTracking()
                    on item.ReturnDocumentId equals returnedDocument.Id into returnDocuments
                from returnedDocument in returnDocuments.DefaultIfEmpty()
                where item.AssetId == query.AssetId
                select new
            {
                item.Id,
                item.AssetId,
                item.HolderType,
                item.HolderId,
                item.CustodyKind,
                item.IssueDocumentId,
                item.ReturnDocumentId,
                IssueWarehouseId = issue.WarehouseId,
                ReturnWarehouseId = returnedDocument == null ? (Guid?)null : returnedDocument.WarehouseId,
                item.Status,
                item.FromUtc,
                item.ToUtc,
                item.RowVersion
            })
            .OrderByDescending(item => item.FromUtc)
            .ThenBy(item => item.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        var accessibleWarehouses = new HashSet<Guid>();
        bool canReadDocuments = await scopeAuthorizationService.HasPermissionAsync(
            userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken);
        if (canReadDocuments)
        {
            foreach (Guid historicalWarehouseId in page.Items
                         .SelectMany(item => new Guid?[] { item.IssueWarehouseId, item.ReturnWarehouseId })
                         .Where(id => id.HasValue)
                         .Select(id => id!.Value)
                         .Distinct())
            {
                if (await scopeAuthorizationService.CanAccessWarehouseAsync(
                        userContext.UserId, historicalWarehouseId, cancellationToken))
                {
                    accessibleWarehouses.Add(historicalWarehouseId);
                }
            }
        }

        var accessibleHolders = new HashSet<(PartyType Type, Guid Id)>();
        bool canReadPartyIdentities = await scopeAuthorizationService.HasPermissionAsync(
            userContext.UserId, PermissionCodes.Employees.View, cancellationToken);
        if (canReadPartyIdentities)
        {
            foreach ((PartyType holderType, Guid holderId) in page.Items
                         .Select(item => (item.HolderType, item.HolderId))
                         .Distinct())
            {
                if (await scopeAuthorizationService.CanAccessPartyAsync(
                        userContext.UserId, holderType, holderId, cancellationToken))
                {
                    accessibleHolders.Add((holderType, holderId));
                }
            }
        }

        var items = page.Items
            .Select(item => new AssetCustodyTimelineResponse(
                item.Id,
                item.AssetId,
                item.HolderType.ToString(),
                accessibleHolders.Contains((item.HolderType, item.HolderId)) ? item.HolderId : null,
                item.CustodyKind.ToString(),
                accessibleWarehouses.Contains(item.IssueWarehouseId) ? item.IssueDocumentId : null,
                item.ReturnWarehouseId.HasValue && accessibleWarehouses.Contains(item.ReturnWarehouseId.Value)
                    ? item.ReturnDocumentId
                    : null,
                item.Status.ToString(),
                item.FromUtc,
                item.ToUtc,
                item.RowVersion))
            .ToList();

        return new PagedResult<AssetCustodyTimelineResponse>(
            items,
            page.Page,
            page.PageSize,
            page.TotalItems);
    }
}
