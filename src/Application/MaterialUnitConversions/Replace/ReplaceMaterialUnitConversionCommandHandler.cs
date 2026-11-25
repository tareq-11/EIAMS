using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Materials;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.MaterialUnitConversions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialUnitConversions.Replace;

internal sealed class ReplaceMaterialUnitConversionCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IApplicationTransaction transaction,
    IMaterialOperationLock materialLock)
    : ICommandHandler<ReplaceMaterialUnitConversionCommand, Guid>
{
    public Task<Result<Guid>> Handle(
        ReplaceMaterialUnitConversionCommand command,
        CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(ct => ReplaceInTransactionAsync(command, ct), cancellationToken);

    private async Task<Result<Guid>> ReplaceInTransactionAsync(
        ReplaceMaterialUnitConversionCommand command,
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
            return Result.Failure<Guid>(MaterialUnitConversionErrors.Forbidden);
        }

        if (command.Factor <= 0)
        {
            return Result.Failure<Guid>(MaterialUnitConversionErrors.FactorMustBePositive);
        }

        await materialLock.AcquireAsync([command.MaterialId], cancellationToken);
        MaterialUnitConversion? oldConversion = await context.MaterialUnitConversions
            .SingleOrDefaultAsync(c => c.MaterialId == command.MaterialId && c.Id == command.ConversionId,
                cancellationToken);
        if (oldConversion is null)
        {
            return Result.Failure<Guid>(MaterialUnitConversionErrors.NotFound(command.ConversionId));
        }

        if (oldConversion.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure<Guid>(MaterialUnitConversionErrors.RowVersionMismatch(
                oldConversion.Id, command.ExpectedRowVersion, oldConversion.RowVersion));
        }

        if (oldConversion.Status != MaterialUnitConversionStatus.Active)
        {
            return Result.Failure<Guid>(MaterialUnitConversionErrors.Archived(oldConversion.Id));
        }

        // Persist the archive first so EF's command ordering cannot insert the new active key first.
        // Both writes remain inside the same transaction: any later insert failure rolls this back.
        oldConversion.Archive();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            int? currentVersion = await context.MaterialUnitConversions
                .AsNoTracking().Where(c => c.Id == command.ConversionId)
                .Select(c => (int?)c.RowVersion).SingleOrDefaultAsync(cancellationToken);
            return Result.Failure<Guid>(MaterialUnitConversionErrors.RowVersionMismatch(
                command.ConversionId, command.ExpectedRowVersion, currentVersion));
        }

        var replacement = MaterialUnitConversion.Create(
            Guid.NewGuid(), oldConversion.MaterialId, oldConversion.FromUnitId, oldConversion.ToBaseUnitId,
            command.Factor);
        context.MaterialUnitConversions.Add(replacement);
        await context.SaveChangesAsync(cancellationToken);
        return replacement.Id;
    }
}
