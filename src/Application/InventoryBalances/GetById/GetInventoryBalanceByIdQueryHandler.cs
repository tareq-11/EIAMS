using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.GetList;
using Domain.Common;
using Domain.InventoryBalances;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryBalances.GetById;

internal sealed class GetInventoryBalanceByIdQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetInventoryBalanceByIdQuery, InventoryBalanceResponse>
{
    public async Task<Result<InventoryBalanceResponse>> Handle(
        GetInventoryBalanceByIdQuery query,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.Inventory.View, cancellationToken))
        {
            return Result.Failure<InventoryBalanceResponse>(InventoryBalanceErrors.Forbidden);
        }

        WarehousePermissionScope access = await scopeAuthorizationService.GetWarehousePermissionScopeAsync(
            userContext.UserId,
            PermissionCodes.Inventory.View,
            cancellationToken);

        if (!access.HasEnterpriseAccess && access.WarehouseIds.Count == 0)
        {
            return Result.Failure<InventoryBalanceResponse>(InventoryBalanceErrors.NotFound(query.BalanceId));
        }

        InventoryBalanceResponse? balance = await InventoryBalanceQuerySupport
            .Build(
                context,
                access.HasEnterpriseAccess,
                access.WarehouseIds.ToArray(),
                balanceId: query.BalanceId)
            .Select(row => row.ToResponse())
            .SingleOrDefaultAsync(cancellationToken);

        // Scope restriction is part of the lookup, so a balance outside the effective scope is
        // indistinguishable from one that does not exist.
        return balance is null
            ? Result.Failure<InventoryBalanceResponse>(InventoryBalanceErrors.NotFound(query.BalanceId))
            : balance;
    }
}
