using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Materials;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.MaterialUnitConversions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialUnitConversions.Remove;

internal sealed class RemoveMaterialUnitConversionCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IMaterialOperationLock materialLock)
    : ICommandHandler<RemoveMaterialUnitConversionCommand>
{
    public Task<Result> Handle(RemoveMaterialUnitConversionCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => RemoveInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result> RemoveInTransactionAsync(
        RemoveMaterialUnitConversionCommand command,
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
            .SingleOrDefaultAsync(
                c => c.MaterialId == command.MaterialId && c.Id == command.ConversionId,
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

        if (conversion.Status != MaterialUnitConversionStatus.Active)
        {
            return Result.Failure(MaterialUnitConversionErrors.Archived(conversion.Id));
        }

        Result usage = await MaterialUnitConversionUsageGuard.EnsureMutableAsync(
            context,
            conversion.Id,
            cancellationToken);

        if (usage.IsFailure)
        {
            return usage;
        }

        conversion.MarkAsRemoved();
        context.MaterialUnitConversions.Remove(conversion);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            int? currentVersion = await context.MaterialUnitConversions
                .AsNoTracking()
                .Where(c => c.Id == command.ConversionId)
                .Select(c => (int?)c.RowVersion)
                .SingleOrDefaultAsync(cancellationToken);
            return Result.Failure(MaterialUnitConversionErrors.RowVersionMismatch(
                command.ConversionId, command.ExpectedRowVersion, currentVersion));
        }

        return Result.Success();
    }
}
