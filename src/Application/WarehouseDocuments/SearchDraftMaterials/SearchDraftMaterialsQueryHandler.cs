using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Application.InventoryAdjustments;
using Application.Materials.GetList;
using Application.Warehouses;
using Domain.Common;
using Domain.Materials;
using Domain.WarehouseDocuments;
using Domain.WarehouseCapabilityOperations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.SearchDraftMaterials;

internal sealed class SearchDraftMaterialsQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext,
    IOptions<WarehouseCapabilityMigrationOptions> migrationOptions)
    : IQueryHandler<SearchDraftMaterialsQuery, PagedResult<MaterialResponse>>
{
    public async Task<Result<PagedResult<MaterialResponse>>> Handle(
        SearchDraftMaterialsQuery query,
        CancellationToken cancellationToken)
    {
        WarehouseDocument? document = await context.WarehouseDocuments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == query.DocumentId, cancellationToken);
        if (document is null || document.DocumentStatus != DocumentStatus.Draft ||
            document.ReversalOfDocumentId is not null)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(
                WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        bool canEdit = document.DocumentType == DocumentType.Adjustment
            ? await AdjustmentWriteAuthorization.HasEditAndPostPermissionsAsync(
                authorization, userContext.UserId, cancellationToken) &&
              await authorization.CanAccessWarehouseAsync(
                  userContext.UserId, document.WarehouseId, cancellationToken)
            : await authorization.HasPermissionInScopeAsync(
                userContext.UserId,
                PermissionCodes.WarehouseDocuments.Edit,
                ScopeType.Warehouse,
                document.WarehouseId,
                cancellationToken);
        if (!canEdit)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(
                WarehouseDocumentErrors.NotFound(query.DocumentId));
        }

        CatalogReadScope? catalogScope = await authorization.GetCatalogReadScopeAsync(
            userContext.UserId, cancellationToken);
        if (catalogScope is null)
        {
            return Result.Failure<PagedResult<MaterialResponse>>(MaterialErrors.Forbidden);
        }

        IQueryable<Guid> visibleDomainIds = CatalogReadVisibility.VisibleDomainIds(context, catalogScope);
        OperationType? requiredOperation = DocumentOperationCapabilityGuard.GetOperationType(document.DocumentType);
        IQueryable<Guid> activeDocumentWarehouseDomainIds = context.WarehouseCapabilities
            .Where(capability => capability.WarehouseId == document.WarehouseId &&
                                 capability.Status == Status.Active)
            .Where(capability => context.MaterialDomains.Any(domain =>
                domain.Id == capability.MaterialDomainId && domain.Status == Status.Active))
            .Where(capability => context.Warehouses.Any(warehouse =>
                warehouse.Id == capability.WarehouseId && warehouse.Status == Status.Active))
            .Where(capability => !migrationOptions.Value.UseOperationCapabilities ||
                !requiredOperation.HasValue ||
                context.WarehouseCapabilityOperations.Any(operation =>
                    operation.CapabilityId == capability.Id && operation.OperationType == requiredOperation.Value))
            .Select(capability => capability.MaterialDomainId);

        string? search = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);
        PagedResult<MaterialResponse> materials = await (
                from material in context.Materials
                join family in context.MaterialFamilies on material.FamilyId equals family.Id
                join category in context.MaterialCategories on family.CategoryId equals category.Id
                join domain in context.MaterialDomains on category.MaterialDomainId equals domain.Id
                join unit in context.UnitsOfMeasure on material.BaseUnitId equals unit.Id
                where material.Status == MaterialStatus.Active
                where visibleDomainIds.Contains(domain.Id)
                where activeDocumentWarehouseDomainIds.Contains(domain.Id)
#pragma warning disable CA1304, CA1311 // Translated by EF Core into SQL UPPER.
                where search == null ||
                      EF.Functions.Like(material.NameAr.ToUpper(), search, SqlLikePattern.EscapeCharacter) ||
                      EF.Functions.Like(material.Code.ToUpper(), search, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
                select new MaterialResponse
                {
                    Id = material.Id,
                    FamilyId = material.FamilyId,
                    NameAr = material.NameAr,
                    NameEn = material.NameEn,
                    Code = material.Code,
                    MaterialKind = material.MaterialKind.ToString(),
                    TrackingType = material.TrackingType.ToString(),
                    HasExpiry = material.HasExpiry,
                    RequiresAssetNumber = MaterialClassification.RequiresAssetNumber(material.MaterialKind),
                    CatalogVersion = material.CatalogVersion,
                    Attributes = material.Attributes,
                    Status = material.Status.ToString(),
                    MaterialDomainId = domain.Id,
                    MaterialDomainName = domain.Name,
                    BaseUnitId = unit.Id,
                    BaseUnitSymbol = unit.Symbol
                })
            .OrderBy(material => material.Code)
            .ThenBy(material => material.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return materials;
    }
}
