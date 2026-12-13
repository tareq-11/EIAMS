using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Application.Materials.GetList;
using Application.Warehouses;
using Domain.Materials;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.SearchCreationMaterials;

internal sealed class CreationMaterialSearchQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : IQueryHandler<CreationMaterialSearchQuery, PagedResult<MaterialResponse>>
{
    public async Task<Result<PagedResult<MaterialResponse>>> Handle(CreationMaterialSearchQuery query, CancellationToken cancellationToken)
    {
        Error? authorizationError = await CreationMaterialEligibility.GetAuthorizationErrorAsync(
            authorization, userContext.UserId, query.WarehouseId, query.DocumentType, query.CreationFlow, cancellationToken);
        if (authorizationError is not null)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(authorizationError);
        }

        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(MaterialErrors.Forbidden);
        }

        IQueryable<MaterialResponse> materials = CreationMaterialEligibility.EligibleMaterials(
            context, scope, query.WarehouseId, query.DocumentType, migrationOptions.Value.UseOperationCapabilities);
        string? search = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);
#pragma warning disable CA1304, CA1311
        materials = materials.Where(material => search == null ||
            EF.Functions.Like(material.NameAr.ToUpper(), search, SqlLikePattern.EscapeCharacter) ||
            EF.Functions.Like(material.Code.ToUpper(), search, SqlLikePattern.EscapeCharacter));
#pragma warning restore CA1304, CA1311
        return await materials.OrderBy(material => material.Code).ThenBy(material => material.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);
    }
}

internal sealed class RecheckCreationMaterialsQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : IQueryHandler<RecheckCreationMaterialsQuery, IReadOnlyList<MaterialResponse>>
{
    public async Task<Result<IReadOnlyList<MaterialResponse>>> Handle(RecheckCreationMaterialsQuery query, CancellationToken cancellationToken)
    {
        if (query.MaterialIds.Count is < 1 or > 100 || query.MaterialIds.Distinct().Count() != query.MaterialIds.Count)
        {
            return Result.Failure<IReadOnlyList<MaterialResponse>>(CreationMaterialErrors.InvalidRecheckRequest);
        }
        Error? authorizationError = await CreationMaterialEligibility.GetAuthorizationErrorAsync(
            authorization, userContext.UserId, query.WarehouseId, query.DocumentType, query.CreationFlow, cancellationToken);
        if (authorizationError is not null)
        {
            return Result.Failure<IReadOnlyList<MaterialResponse>>(authorizationError);
        }

        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<IReadOnlyList<MaterialResponse>>(MaterialErrors.Forbidden);
        }
        List<MaterialResponse> eligible = await CreationMaterialEligibility.EligibleMaterials(
                context, scope, query.WarehouseId, query.DocumentType, migrationOptions.Value.UseOperationCapabilities)
            .Where(material => query.MaterialIds.Contains(material.Id))
            .OrderBy(material => material.Code).ThenBy(material => material.Id)
            .ToListAsync(cancellationToken);
        return eligible;
    }
}

internal static class CreationMaterialErrors
{
    public static readonly Error InvalidRecheckRequest = Error.Problem(
        "WarehouseDocuments.InvalidMaterialRecheck",
        "Provide between 1 and 100 distinct material ids.");
}
