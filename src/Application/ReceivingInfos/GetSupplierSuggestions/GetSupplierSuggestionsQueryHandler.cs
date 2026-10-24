using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Searching;
using Application.ReceivingInfos;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.ReceivingInfos.GetSupplierSuggestions;

internal sealed class GetSupplierSuggestionsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService authorizationService)
    : IQueryHandler<GetSupplierSuggestionsQuery, IReadOnlyList<SupplierSuggestionResponse>>
{
    public async Task<Result<IReadOnlyList<SupplierSuggestionResponse>>> Handle(
        GetSupplierSuggestionsQuery query,
        CancellationToken cancellationToken)
    {
        WarehousePermissionScope access = await authorizationService.GetWarehousePermissionScopeAsync(
            userContext.UserId, PermissionCodes.WarehouseDocuments.View, cancellationToken);
        if (!access.HasEnterpriseAccess && access.WarehouseIds.Count == 0)
        {
            return new List<SupplierSuggestionResponse>();
        }

        Guid[] allowedWarehouseIds = access.WarehouseIds.ToArray();
        string? search = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        List<SupplierSuggestionResponse> suppliers = await (
                from info in context.ReceivingInfos.AsNoTracking()
                join document in context.WarehouseDocuments.AsNoTracking() on info.Id equals document.Id
                where access.HasEnterpriseAccess || allowedWarehouseIds.Contains(document.WarehouseId)
#pragma warning disable CA1304, CA1311 // Translated by EF Core into SQL UPPER.
                where search == null ||
                    EF.Functions.Like(info.SupplierRef.ToUpper(), search, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
                select info.SupplierRef)
            .Distinct()
            .OrderBy(name => name)
            .Take(20)
            .Select(name => new SupplierSuggestionResponse(name))
            .ToListAsync(cancellationToken);

        return suppliers;
    }
}
