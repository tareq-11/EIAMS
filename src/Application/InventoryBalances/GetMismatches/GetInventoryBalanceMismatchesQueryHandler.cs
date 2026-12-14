using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.InventoryBalances.Reconciliation;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.InventoryBalances.GetMismatches;

internal sealed class GetInventoryBalanceMismatchesQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService authorization,
    IInventoryBalanceMismatchPageReader reader)
    : IQueryHandler<GetInventoryBalanceMismatchesQuery, InventoryBalanceMismatchPageResponse>
{
    public async Task<Result<InventoryBalanceMismatchPageResponse>> Handle(
        GetInventoryBalanceMismatchesQuery query,
        CancellationToken cancellationToken)
    {
        Result<Guid[]> scopeResult = await InventoryBalanceMismatchScopeResolver.ResolveAsync(
            context, authorization, userContext.UserId, query.WarehouseId, cancellationToken);
        if (scopeResult.IsFailure)
        {
            return Result.Failure<InventoryBalanceMismatchPageResponse>(scopeResult.Error);
        }

        if (scopeResult.Value.Length == 0)
        {
            return Result.Success(new InventoryBalanceMismatchPageResponse(
                [], query.Page, query.PageSize, 0, 0,
                new InventoryBalanceReconciliationSummary(0, 0, 0, 0, 0)));
        }

        InventoryBalanceReconciliationResult read = await reader.ReadAsync(
            scopeResult.Value, query.MaterialId, query.Page, query.PageSize, cancellationToken);
        return await InventoryBalanceMismatchPresentation.ToPageAsync(
            context, read, cancellationToken);
    }
}

internal static class InventoryBalanceMismatchPresentation
{
    public static async Task<InventoryBalanceMismatchPageResponse> ToPageAsync(
        IApplicationDbContext context,
        InventoryBalanceReconciliationResult read,
        CancellationToken cancellationToken)
    {
        Guid[] warehouseIds = read.Items.Select(item => item.WarehouseId).Distinct().ToArray();
        Guid[] materialIds = read.Items.Select(item => item.MaterialId).Distinct().ToArray();
        Dictionary<Guid, WarehouseLabel> warehouses = await context.Warehouses.AsNoTracking()
            .Where(warehouse => warehouseIds.Contains(warehouse.Id))
            .Select(warehouse => new WarehouseLabel(warehouse.Id, warehouse.Code, warehouse.Name))
            .ToDictionaryAsync(warehouse => warehouse.Id, cancellationToken);
        Dictionary<Guid, MaterialLabel> materials = await context.Materials.AsNoTracking()
            .Where(material => materialIds.Contains(material.Id))
            .Select(material => new MaterialLabel(material.Id, material.Code, material.NameAr))
            .ToDictionaryAsync(material => material.Id, cancellationToken);

        InventoryBalanceMismatchResponse[] items = read.Items.Select(item =>
        {
            WarehouseLabel warehouse = warehouses[item.WarehouseId];
            MaterialLabel material = materials[item.MaterialId];
            return new InventoryBalanceMismatchResponse(
                item.WarehouseId,
                warehouse.Code,
                warehouse.Name,
                item.MaterialId,
                material.Code,
                material.NameAr,
                item.Kind,
                item.BalanceId,
                item.CachedQuantity,
                item.LedgerQuantity,
                item.Difference,
                item.MovementCount,
                item.BalanceRowVersion,
                item.LastMovementPostedAtUtc);
        }).ToArray();

        return new InventoryBalanceMismatchPageResponse(
            items,
            read.Page,
            read.PageSize,
            read.Summary.MismatchCount,
            read.Summary.MismatchCount == 0
                ? 0
                : (int)Math.Ceiling(read.Summary.MismatchCount / (double)read.PageSize),
            read.Summary);
    }

    private sealed record WarehouseLabel(Guid Id, string Code, string Name);
    private sealed record MaterialLabel(Guid Id, string Code, string NameAr);
}

public sealed class GetInventoryBalanceMismatchesQueryValidator
    : AbstractValidator<GetInventoryBalanceMismatchesQuery>
{
    public GetInventoryBalanceMismatchesQueryValidator()
    {
        RuleFor(query => query.WarehouseId).Must(id => id is null || id != Guid.Empty)
            .WithMessage("معرّف المستودع غير صالح.");
        RuleFor(query => query.MaterialId).Must(id => id is null || id != Guid.Empty)
            .WithMessage("معرّف المادة غير صالح.");
        RuleFor(query => query.Page).InclusiveBetween(1, PaginationDefaults.MaximumPage)
            .WithMessage("رقم الصفحة خارج النطاق المدعوم.");
        RuleFor(query => query.PageSize).InclusiveBetween(1, 500)
            .WithMessage("حجم الصفحة يجب أن يكون بين 1 و500.");
    }
}
