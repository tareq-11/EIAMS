using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Materials;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.MaterialUnitConversions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialUnitConversions.Archive;

internal sealed class ArchiveMaterialUnitConversionCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IMaterialOperationLock materialLock)
    : ICommandHandler<ArchiveMaterialUnitConversionCommand>
{
    public Task<Result> Handle(ArchiveMaterialUnitConversionCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => ArchiveInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> ArchiveInTransactionAsync(
        ArchiveMaterialUnitConversionCommand command,
        CancellationToken cancellationToken)
    {
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Materials.Manage,
            ScopeType.Enterprise,
            scopeId: null,
            cancellationToken);
        if (!authorized)
        {
            return Result.Failure(MaterialUnitConversionErrors.Forbidden);
        }

        await materialLock.AcquireAsync([command.MaterialId], cancellationToken);
        MaterialUnitConversion? conversion = await context.MaterialUnitConversions
            .SingleOrDefaultAsync(c => c.MaterialId == command.MaterialId && c.Id == command.ConversionId,
                cancellationToken);
        if (conversion is null)
        {
            return Result.Failure(MaterialUnitConversionErrors.NotFound(command.ConversionId));
        }

        if (conversion.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(MaterialUnitConversionErrors.RowVersionMismatch(
                conversion.Id, command.ExpectedRowVersion, conversion.RowVersion));
        }

        if (!conversion.Archive())
        {
            return Result.Success();
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            int? currentVersion = await context.MaterialUnitConversions
                .AsNoTracking().Where(c => c.Id == command.ConversionId)
                .Select(c => (int?)c.RowVersion).SingleOrDefaultAsync(cancellationToken);
            return Result.Failure(MaterialUnitConversionErrors.RowVersionMismatch(
                command.ConversionId, command.ExpectedRowVersion, currentVersion));
        }

        return Result.Success();
    }
}
