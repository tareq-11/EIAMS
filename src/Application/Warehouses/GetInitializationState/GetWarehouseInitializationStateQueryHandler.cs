using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Warehouses.GetInitializationState;

internal sealed class GetWarehouseInitializationStateQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetWarehouseInitializationStateQuery, WarehouseInitializationStateResponse>
{
    public async Task<Result<WarehouseInitializationStateResponse>> Handle(
        GetWarehouseInitializationStateQuery query,
        CancellationToken cancellationToken)
    {
        // 1. Verify the warehouse exists. Surfaces a 404 (WarehouseErrors.NotFound) so
        //    the wire shape is consistent with the rest of the warehouse surface.
        if (!await context.Warehouses.AnyAsync(w => w.Id == query.WarehouseId, cancellationToken))
        {
            return Result.Failure<WarehouseInitializationStateResponse>(
                WarehouseErrors.NotFound(query.WarehouseId));
        }

        // 2. Authorize at Warehouse scope for warehouse.view, matching the rest of the
        //    warehouse read surface (see GetWarehouseByIdQueryHandler).
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Warehouses.View,
            ScopeType.Warehouse,
            query.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<WarehouseInitializationStateResponse>(
                WarehouseErrors.NotFound(query.WarehouseId));
        }

        // 3. Read the explicit state row. There is at most one per warehouse by the
        //    unique index ix_warehouse_initialization_states_warehouse_id.
        WarehouseInitializationState? state = await context.WarehouseInitializationStates
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.WarehouseId == query.WarehouseId, cancellationToken);

        if (state is null)
        {
            // No explicit row. The warehouse may be un-initialized, or — for very old
            // warehouses whose Opening was posted before the state row existed — may
            // already have Opening movements without a state row. We disambiguate
            // by checking the StockMovement table.
            bool hasOpeningMovement = await context.StockMovements
                .AsNoTracking()
                .AnyAsync(
                    m => m.WarehouseId == query.WarehouseId
                         && m.MovementType == MovementType.Opening
                         && m.QuantityDelta > 0,
                    cancellationToken);

            return new WarehouseInitializationStateResponse
            {
                WarehouseId = query.WarehouseId,
                Status = hasOpeningMovement
                    ? WarehouseInitializationStateStatuses.Initialized
                    : WarehouseInitializationStateStatuses.NotInitialized,
                SourceDocumentId = null,
                AsOfDate = null,
                IsZeroStock = false
            };
        }

        string statusString = state.Status switch
        {
            InitializationStatus.Initialized =>
                state.IsZeroStock
                    ? WarehouseInitializationStateStatuses.ZeroStock
                    : WarehouseInitializationStateStatuses.Initialized,
            InitializationStatus.Reversed => WarehouseInitializationStateStatuses.Reversed,
            _ => WarehouseInitializationStateStatuses.NotInitialized
        };

        return new WarehouseInitializationStateResponse
        {
            WarehouseId = state.WarehouseId,
            Status = statusString,
            SourceDocumentId = state.SourceDocumentId,
            AsOfDate = state.AsOfDate,
            IsZeroStock = state.IsZeroStock,
            InitializedAtUtc = state.InitializedAtUtc,
            InitializedBy = state.InitializedBy,
            ReversedAtUtc = state.ReversedAtUtc,
            ReversedBy = state.ReversedBy
        };
    }
}
