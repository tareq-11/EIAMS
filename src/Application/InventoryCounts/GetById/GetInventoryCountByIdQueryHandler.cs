using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.InventoryCounts;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryCounts.GetById;

internal sealed class GetInventoryCountByIdQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryCountByIdQuery, InventoryCountDetailsResponse>
{
    public async Task<Result<InventoryCountDetailsResponse>> Handle(GetInventoryCountByIdQuery query, CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.InventoryCounts.View, cancellationToken))
        {
            return Result.Failure<InventoryCountDetailsResponse>(InventoryCountErrors.Forbidden);
        }

        InventoryCount? count = await context.InventoryCounts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == query.CountId, cancellationToken);
        if (count is null || !await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId, PermissionCodes.InventoryCounts.View, ScopeType.Warehouse, count.WarehouseId, cancellationToken))
        {
            return Result.Failure<InventoryCountDetailsResponse>(InventoryCountErrors.NotFound(query.CountId));
        }

        var lineStats = await context.InventoryCountLines
            .AsNoTracking()
            .Where(item => item.CountId == count.Id)
            .Select(item => new
            {
                IsCounted = item.ActualQuantity != null,
                HasVariance = item.Difference != null && item.Difference != 0,
                Diff = item.Difference
            })
            .ToListAsync(cancellationToken);

        int totalLines = lineStats.Count;
        int countedLines = lineStats.Count(x => x.IsCounted);
        int varianceLines = lineStats.Count(x => x.HasVariance);
        decimal totalAbsoluteDifference = lineStats.Sum(x => Math.Abs(x.Diff.GetValueOrDefault()));
        var summary = new InventoryCountSummaryResponse(
            totalLines, countedLines, varianceLines, totalAbsoluteDifference);

        // B3: the settlement state is observable without any join guesswork - "NotRequired" when
        // no line has a non-zero difference, "Pending" when variances exist but no adjustment
        // covers the count yet, "Settled" once it does (closing with unsettled variances remains
        // allowed and stays visible here).
        InventoryAdjustmentLink? adjustment = await context.InventoryAdjustments.AsNoTracking()
            .Where(item => item.CountId == count.Id)
            .OrderBy(item => item.Id)
            .Select(item => new InventoryAdjustmentLink(item.Id, item.Status))
            .FirstOrDefaultAsync(cancellationToken);

        bool hasSettleableVariance = lineStats.Any(x => x.HasVariance);
        // A variance is settled only when its adjustment document is actually POSTED: a Draft
        // adjustment has not moved the ledger yet and a Reversed one has been compensated, so in
        // both cases the variance is still open and the count must keep saying so.
        bool posted = adjustment is not null
            && adjustment.Status == Domain.Common.InventoryAdjustmentStatus.Posted;
        CountSettlementStatus settlementStatus = CountSettlementStatus.NotRequired;
        if (hasSettleableVariance)
        {
            settlementStatus = posted
                ? CountSettlementStatus.Settled
                : CountSettlementStatus.Pending;
        }
        var settlement = new InventoryCountSettlementResponse(
            settlementStatus,
            settlementStatus == CountSettlementStatus.NotRequired ? null : adjustment?.Id,
            settlementStatus == CountSettlementStatus.NotRequired ? null : adjustment?.Status);

        return new InventoryCountDetailsResponse(count.Id, count.WarehouseId, count.CountType, count.ScopeType,
            count.ScopeMaterialDomainId, count.FreezePolicy, count.Status, count.RowVersion,
            count.PlannedAtUtc, count.StartedAtUtc, count.CompletedAtUtc, count.ClosedAtUtc,
            count.AbortedAtUtc, summary, settlement);
    }

    private sealed record InventoryAdjustmentLink(Guid Id, Domain.Common.InventoryAdjustmentStatus Status);
}
