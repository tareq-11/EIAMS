using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.WarehouseDocuments.Opening;

/// <summary>
/// Records explicit zero-stock initialization for a warehouse (PRD §6.10, D-OPEN-02).
/// </summary>
/// <remarks>
/// <para>
/// Use only when the warehouse physically contains no inventory at the approved cut-off
/// date. Produces no document, no Opening stock movements, and no Asset records — just
/// the canonical <see cref="WarehouseInitializationState"/> row with
/// <see cref="WarehouseInitializationState.IsZeroStock"/> = true.
/// </para>
/// <para>
/// Refused if the warehouse already has an initialization row in
/// <see cref="InitializationStatus.Initialized"/> or if any Opening stock movement
/// already exists for this warehouse. Both defenses are also DB-level.
/// </para>
/// <para>
/// Requires <c>document.create</c> at Warehouse scope (D-RBAC-02 / D-OPEN-02): this
/// permission is intentionally not granted at Site or Enterprise scope, so a Site- or
/// Enterprise-scoped Warehouse Manager cannot invoke this command even by API call.
/// </para>
/// </remarks>
public sealed record ZeroStockInitializeWarehouseCommand(
    Guid WarehouseId,
    DateOnly AsOfDate) : ICommand<Guid>;

internal sealed class ZeroStockInitializeWarehouseCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDateTimeProvider dateTimeProvider,
    IApplicationTransaction transaction)
    : ICommandHandler<ZeroStockInitializeWarehouseCommand, Guid>
{
    public async Task<Result<Guid>> Handle(
        ZeroStockInitializeWarehouseCommand command,
        CancellationToken cancellationToken)
    {
        if (!await scopeAuthorizationService.HasPermissionAsync(
                userContext.UserId, PermissionCodes.WarehouseDocuments.Create, cancellationToken))
        {
            return Result.Failure<Guid>(WarehouseDocumentErrors.Forbidden);
        }

        // D-RBAC-02: document.create is allowed only at Warehouse scope (per the seeded
        // permission_allowed_scope_types row), so this check fails closed for any
        // Site/Enterprise-scoped Manager. The global check above distinguishes a missing
        // operation permission from a missing or inaccessible warehouse.
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.WarehouseDocuments.Create,
            ScopeType.Warehouse,
            command.WarehouseId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        return await transaction.ExecuteAsync(
            async ct => await RecordInTransactionAsync(command, ct),
            cancellationToken);
    }

    private async Task<Result<Guid>> RecordInTransactionAsync(
        ZeroStockInitializeWarehouseCommand command,
        CancellationToken cancellationToken)
    {
        // BE-INF-BUG-001: the scope check above compares ids without loading the warehouse,
        // so a matching assignment for a missing/inactive warehouse would otherwise reach
        // the insert (raw FK 500 / silent success). Load it here, inside the transaction,
        // following WarehouseDocumentDraftFactory/DocumentPostingCoordinator conventions.
        Warehouse? warehouse = await context.Warehouses
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == command.WarehouseId, cancellationToken);

        if (warehouse is null)
        {
            return Result.Failure<Guid>(WarehouseErrors.NotFound(command.WarehouseId));
        }

        if (warehouse.Status != Status.Active)
        {
            return Result.Failure<Guid>(WarehouseErrors.Inactive(command.WarehouseId));
        }

        // Any existing state row (Initialized, zero-stock, or Reversed) blocks a second
        // initialization; loading unfiltered also keeps a Reversed row from reaching the
        // unique warehouse_id index as a raw 500 (BE-INF-BUG-003 disposition).
        WarehouseInitializationState? existingState = await context.WarehouseInitializationStates
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.WarehouseId == command.WarehouseId,
                cancellationToken);

        if (existingState is not null)
        {
            return Result.Failure<Guid>(OpeningDocumentErrors.WarehouseAlreadyInitialized(
                command.WarehouseId,
                existingState.AsOfDate,
                existingState.IsZeroStock));
        }

        // Belt-and-braces: even if the warehouse-level state row were missing, refuse the
        // zero-stock path if any positive Opening movement already exists for the warehouse.
        bool hasOpeningMovement = await context.StockMovements
            .AsNoTracking()
            .AnyAsync(
                m => m.WarehouseId == command.WarehouseId && m.MovementType == MovementType.Opening && m.QuantityDelta > 0,
                cancellationToken);

        if (hasOpeningMovement)
        {
            return Result.Failure<Guid>(OpeningDocumentErrors.AlreadyInitialized(
                command.WarehouseId,
                Guid.Empty));
        }

        DateTime nowUtc = dateTimeProvider.UtcNow;

        var state = WarehouseInitializationState.RecordZeroStock(
            command.WarehouseId,
            command.AsOfDate,
            nowUtc,
            userContext.UserIdOrDefault);

        context.WarehouseInitializationStates.Add(state);

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success(state.Id);
    }
}
