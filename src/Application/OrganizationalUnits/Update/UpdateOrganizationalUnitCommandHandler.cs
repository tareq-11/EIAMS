using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.OrganizationalUnits;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.OrganizationalUnits.Update;

internal sealed class UpdateOrganizationalUnitCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : ICommandHandler<UpdateOrganizationalUnitCommand>
{
    public async Task<Result> Handle(UpdateOrganizationalUnitCommand command, CancellationToken cancellationToken)
    {
        OrganizationalUnit? unit = await context.OrganizationalUnits
            .SingleOrDefaultAsync(u => u.Id == command.OrganizationalUnitId, cancellationToken);

        if (unit is null)
        {
            return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
        }

        // Conceal an out-of-scope record as 404 before evaluating the manage permission:
        // a caller who cannot even see this unit must not learn it exists via a 403.
        if (!await scopeAuthorizationService.CanAccessOrganizationalUnitAsync(
                userContext.UserId, unit.Id, cancellationToken))
        {
            return Result.Failure(OrganizationalUnitErrors.NotFound(command.OrganizationalUnitId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.OrganizationalUnits.Manage,
            ScopeType.Site,
            unit.SiteId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure(OrganizationalUnitErrors.Forbidden);
        }

        if (!OrganizationalUnitTypes.TryParse(command.UnitType, out OrganizationalUnitType unitType))
        {
            return Result.Failure(OrganizationalUnitErrors.UnitTypeNotSupported(command.UnitType));
        }

        OrganizationalUnitType? parentType = null;

        if (unit.ParentId is not null)
        {
            OrganizationalUnit? parent = await context.OrganizationalUnits
                .SingleOrDefaultAsync(u => u.Id == unit.ParentId, cancellationToken);

            if (parent is null)
            {
                return Result.Failure(OrganizationalUnitErrors.ParentNotFound(unit.ParentId.Value));
            }

            parentType = parent.UnitType;
        }

        List<OrganizationalUnitType> directChildTypes = await context.OrganizationalUnits
            .Where(u => u.ParentId == unit.Id)
            .Select(u => u.UnitType)
            .ToListAsync(cancellationToken);

        Error? typeChangeError = OrganizationalUnitHierarchy.ValidateTypeChange(
            unitType,
            parentType,
            directChildTypes);

        if (typeChangeError is not null)
        {
            return Result.Failure(typeChangeError);
        }

        unit.UpdateDetails(command.Name, unitType);

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
