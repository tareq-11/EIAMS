using Application.Abstractions.Warehouses;
using Application.Warehouses;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.WarehouseDocuments;

internal static class DocumentOperationCapabilityGuard
{
    public static Task<Result> EnsureLineOperationAsync(
        WarehouseDocument document,
        Guid materialDomainId,
        ICapabilityCheckService capabilityCheckService,
        IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
        CancellationToken cancellationToken)
    {
        Task<Result> activeCapability = capabilityCheckService.EnsureDomainCapabilitiesActiveAsync(
            document.WarehouseId, [materialDomainId], cancellationToken);
        return EnsureOperationAfterActiveCapabilityAsync(
            activeCapability, document, materialDomainId, capabilityCheckService, migrationOptions, cancellationToken);
    }

    private static async Task<Result> EnsureOperationAfterActiveCapabilityAsync(
        Task<Result> activeCapabilityTask,
        WarehouseDocument document,
        Guid materialDomainId,
        ICapabilityCheckService capabilityCheckService,
        IOptions<WarehouseCapabilityMigrationOptions> migrationOptions,
        CancellationToken cancellationToken)
    {
        Result activeCapability = await activeCapabilityTask;
        if (activeCapability.IsFailure)
        {
            return activeCapability;
        }

        if (!migrationOptions.Value.UseOperationCapabilities)
        {
            return Result.Success();
        }

        OperationType? operation = GetOperationType(document.DocumentType);

        return operation is { } value
            ? await capabilityCheckService.EnsureAllowedAsync(
                document.WarehouseId, materialDomainId, value, cancellationToken)
            : Result.Success();
    }

    internal static OperationType? GetOperationType(DocumentType documentType) => documentType switch
    {
        DocumentType.Receiving => OperationType.Receiving,
        DocumentType.Issue => OperationType.Issue,
        DocumentType.Transfer => OperationType.Transfer,
        DocumentType.Return => OperationType.Return,
        DocumentType.Adjustment => OperationType.Adjustment,
        DocumentType.Opening => OperationType.Opening,
        _ => null
    };
}
