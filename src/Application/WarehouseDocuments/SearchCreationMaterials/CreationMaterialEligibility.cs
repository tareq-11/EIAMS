using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.InventoryAdjustments;
using Application.Materials.GetList;
using Application.WarehouseDocuments;
using Domain.Common;
using Domain.Materials;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments.SearchCreationMaterials;

internal static class CreationMaterialEligibility
{
    public static async Task<Error?> GetAuthorizationErrorAsync(
        IScopeAuthorizationService authorization,
        Guid userId,
        Guid warehouseId,
        DocumentType documentType,
        WarehouseDocumentCreationFlow creationFlow,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(creationFlow) || !IsSupported(documentType) ||
            documentType != DocumentType.Adjustment && creationFlow != WarehouseDocumentCreationFlow.CompleteDraft)
        {
            return WarehouseDocumentErrors.Forbidden;
        }

        bool authorized = documentType == DocumentType.Adjustment
            ? await AdjustmentWriteAuthorization.HasCreateAndPostPermissionsAsync(authorization, userId, cancellationToken)
            : await authorization.HasPermissionAsync(userId, PermissionCodes.WarehouseDocuments.Create, cancellationToken);

        if (creationFlow == WarehouseDocumentCreationFlow.CompleteDraft)
        {
            authorized = authorized &&
                await authorization.HasPermissionAsync(userId, PermissionCodes.WarehouseDocuments.Edit, cancellationToken) &&
                await authorization.HasPermissionAsync(userId, PermissionCodes.WarehouseDocuments.View, cancellationToken);
        }

        if (!authorized)
        {
            return WarehouseDocumentErrors.Forbidden;
        }

        return await authorization.CanAccessWarehouseAsync(userId, warehouseId, cancellationToken)
            ? null
            : WarehouseErrors.NotFound(warehouseId);
    }

    public static IQueryable<MaterialResponse> EligibleMaterials(
        IApplicationDbContext context,
        CatalogReadScope catalogScope,
        Guid warehouseId,
        DocumentType documentType,
        bool useOperationCapabilities)
    {
        IQueryable<Guid> visibleDomainIds = CatalogReadVisibility.VisibleDomainIds(context, catalogScope);
        OperationType? requiredOperation = DocumentOperationCapabilityGuard.GetOperationType(documentType);
        IQueryable<Guid> allowedDomainIds = context.WarehouseCapabilities
            .Where(capability => capability.WarehouseId == warehouseId && capability.Status == Status.Active)
            .Where(capability => context.MaterialDomains.Any(domain =>
                domain.Id == capability.MaterialDomainId && domain.Status == Status.Active))
            .Where(capability => context.Warehouses.Any(warehouse =>
                warehouse.Id == capability.WarehouseId && warehouse.Status == Status.Active))
            .Where(capability => !useOperationCapabilities || !requiredOperation.HasValue ||
                context.WarehouseCapabilityOperations.Any(operation =>
                    operation.CapabilityId == capability.Id && operation.OperationType == requiredOperation.Value))
            .Select(capability => capability.MaterialDomainId);

        return from material in context.Materials
               join family in context.MaterialFamilies on material.FamilyId equals family.Id
               join category in context.MaterialCategories on family.CategoryId equals category.Id
               join domain in context.MaterialDomains on category.MaterialDomainId equals domain.Id
               join unit in context.UnitsOfMeasure on material.BaseUnitId equals unit.Id
               where material.Status == MaterialStatus.Active
               where visibleDomainIds.Contains(domain.Id) && allowedDomainIds.Contains(domain.Id)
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
               };
    }

    private static bool IsSupported(DocumentType type) => type is DocumentType.Receiving or DocumentType.Issue or
        DocumentType.Transfer or DocumentType.Return or DocumentType.Opening or DocumentType.Adjustment;
}
