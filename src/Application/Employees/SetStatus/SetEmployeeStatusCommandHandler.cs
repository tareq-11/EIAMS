using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Employees.SetStatus;

internal sealed class SetEmployeeStatusCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<SetEmployeeStatusCommand>
{
    public Task<Result> Handle(SetEmployeeStatusCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                await applicationLock.AcquireAsync($"employee-lifecycle:{command.EmployeeId}", ct);
                return await SetStatusAsync(command, ct);
            },
            cancellationToken);

    private async Task<Result> SetStatusAsync(
        SetEmployeeStatusCommand command,
        CancellationToken cancellationToken)
    {
        Employee? employee = await context.Employees
            .SingleOrDefaultAsync(e => e.Id == command.EmployeeId, cancellationToken);

        if (employee is null)
        {
            return Result.Failure(EmployeeErrors.NotFound(command.EmployeeId));
        }

        OrganizationalUnit? orgUnit = await context.OrganizationalUnits
            .SingleOrDefaultAsync(u => u.Id == employee.OrgUnitId, cancellationToken);

        if (orgUnit is null)
        {
            return Result.Failure(EmployeeErrors.OrganizationalUnitNotFound(employee.OrgUnitId));
        }

        // An employee outside the caller's organizational-unit scope is concealed as 404.
        if (!await scopeAuthorizationService.CanAccessOrganizationalUnitAsync(
                userContext.UserId, employee.OrgUnitId, cancellationToken))
        {
            return Result.Failure(EmployeeErrors.NotFound(command.EmployeeId));
        }

        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Employees.Manage,
            ScopeType.Site,
            orgUnit.SiteId,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure(EmployeeErrors.Forbidden);
        }

        // Parity with the dedicated lifecycle paths: the generic status path must not bypass
        // Depart (Inactive: preconditions, linked-user suspension, token revocation) or
        // Return (Active: preconditions, linked-user reactivation).
        if (command.Status == Status.Inactive && employee.Status != Status.Active)
        {
            return Result.Failure(EmployeeErrors.CannotDepartInactiveEmployee);
        }

        if (command.Status == Status.Active && employee.Status != Status.Inactive)
        {
            return Result.Failure(EmployeeErrors.CannotReturnActiveEmployee);
        }

        // The link is preserved: a status change is a lifecycle transition, never an unlink.
        User? linkedUser = await context.Users
            .SingleOrDefaultAsync(item => item.EmployeeId == employee.Id, cancellationToken);

        employee.SetStatus(command.Status);

        if (command.Status == Status.Inactive)
        {
            if (linkedUser is not null && linkedUser.Status == UserStatus.Active)
            {
                linkedUser.SetStatus(UserStatus.Suspended);

                List<RefreshToken> activeTokens = await context.RefreshTokens
                    .Where(token => token.UserId == linkedUser.Id && token.RevokedOnUtc == null)
                    .ToListAsync(cancellationToken);

                foreach (RefreshToken token in activeTokens)
                {
                    token.Revoke(dateTimeProvider.UtcNow);
                }
            }
        }
        else if (linkedUser is not null && linkedUser.Status == UserStatus.Suspended)
        {
            linkedUser.SetStatus(UserStatus.Active);
        }

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
