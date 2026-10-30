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
        if (!migrationOptions.Value.UseOperationCapabilities)
        {
            return Task.FromResult(Result.Success());
        }

        OperationType? operation = document.DocumentType switch
        {
            DocumentType.Receiving => OperationType.Receiving,
            DocumentType.Issue => OperationType.Issue,
            DocumentType.Transfer => OperationType.Transfer,
            DocumentType.Return => OperationType.Return,
            DocumentType.Adjustment => OperationType.Adjustment,
            DocumentType.Opening => OperationType.Opening,
            _ => null
        };

        return operation is { } value
            ? capabilityCheckService.EnsureAllowedAsync(
                document.WarehouseId, materialDomainId, value, cancellationToken)
            : Task.FromResult(Result.Success());
    }
}
