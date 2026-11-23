using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.OrganizationalUnits;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.OrganizationalUnits.Create;

internal sealed class CreateOrganizationalUnitCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDatabaseExceptionClassifier databaseExceptionClassifier)
    : ICommandHandler<CreateOrganizationalUnitCommand, Guid>
{
    public Task<Result<Guid>> Handle(CreateOrganizationalUnitCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
                    userContext.UserId,
                    PermissionCodes.OrganizationalUnits.Manage,
                    ScopeType.Site,
                    command.SiteId,
                    ct);

                if (!authorized)
                {
                    return Result.Failure<Guid>(OrganizationalUnitErrors.Forbidden);
                }

                // Confirm the site without tracking it, then take the same site-wide lock used by
                // status changes so a child cannot be created while its ancestors are deactivated.
                Guid? siteId = await context.Sites
                    .AsNoTracking()
                    .Where(site => site.Id == command.SiteId)
                    .Select(site => (Guid?)site.Id)
                    .SingleOrDefaultAsync(ct);

                if (siteId is null)
                {
                    return Result.Failure<Guid>(OrganizationalUnitErrors.SiteNotFound(command.SiteId));
                }

                await applicationLock.AcquireAsync($"organizational-unit-tree:{siteId.Value}", ct);

                if (!OrganizationalUnitTypes.TryParse(command.UnitType, out OrganizationalUnitType unitType))
                {
                    return Result.Failure<Guid>(OrganizationalUnitErrors.UnitTypeNotSupported(command.UnitType));
                }

                // Re-read the parent after acquiring the lock; a competing status change may have
                // deactivated it while this create was waiting for the lock.
                if (command.ParentId is Guid parentId)
                {
                    OrganizationalUnit? parent = await context.OrganizationalUnits
                        .SingleOrDefaultAsync(item => item.Id == parentId, ct);

                    if (parent is null)
                    {
                        return Result.Failure<Guid>(OrganizationalUnitErrors.ParentNotFound(parentId));
                    }

                    if (parent.Status != Status.Active)
                    {
                        return Result.Failure<Guid>(OrganizationalUnitErrors.ParentInactive(parentId));
                    }

                    Error? parentError = OrganizationalUnitHierarchy.ValidateParent(
                        unitType,
                        parent.UnitType,
                        parent.Id,
                        parent.SiteId,
                        command.SiteId);

                    if (parentError is not null)
                    {
                        return Result.Failure<Guid>(parentError);
                    }
                }

                string code = command.Code.Trim();

                bool codeAlreadyUsed = await context.OrganizationalUnits.AnyAsync(
                    item => item.SiteId == command.SiteId
                        && item.Code == code
                        && item.Status == Status.Active,
                    ct);

                if (codeAlreadyUsed)
                {
                    return Result.Failure<Guid>(OrganizationalUnitErrors.CodeNotUnique(code));
                }

                var unit = OrganizationalUnit.Create(
                    Guid.NewGuid(),
                    command.SiteId,
                    command.ParentId,
                    command.Name,
                    code,
                    unitType);

                context.OrganizationalUnits.Add(unit);

                try
                {
                    await context.SaveChangesAsync(ct);
                }
                catch (DbUpdateException exception) when (databaseExceptionClassifier.IsUniqueConstraintViolation(
                    exception,
                    "ix_organizational_units_site_id_code"))
                {
                    return Result.Failure<Guid>(OrganizationalUnitErrors.CodeNotUnique(code));
                }

                return unit.Id;
            },
            cancellationToken);
}
