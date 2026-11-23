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

namespace Application.Employees.Depart;

internal sealed class DepartEmployeeCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<DepartEmployeeCommand>
{
    public Task<Result> Handle(DepartEmployeeCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                await applicationLock.AcquireAsync($"employee-lifecycle:{command.EmployeeId}", ct);
                return await DepartAsync(command, ct);
            },
            cancellationToken);

    private async Task<Result> DepartAsync(
        DepartEmployeeCommand command,
        CancellationToken cancellationToken)
    {
        Employee? employee = await context.Employees
            .SingleOrDefaultAsync(item => item.Id == command.EmployeeId, cancellationToken);

        if (employee is null)
        {
            return Result.Failure(EmployeeErrors.NotFound(command.EmployeeId));
        }

        OrganizationalUnit? orgUnit = await context.OrganizationalUnits
            .SingleOrDefaultAsync(unit => unit.Id == employee.OrgUnitId, cancellationToken);

        if (orgUnit is null)
        {
            return Result.Failure(EmployeeErrors.OrganizationalUnitNotFound(employee.OrgUnitId));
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

        if (employee.Status != Status.Active)
        {
            return Result.Failure(EmployeeErrors.CannotDepartInactiveEmployee);
        }

        // The link is preserved: departure is a lifecycle transition, never an unlink.
        User? linkedUser = await context.Users
            .SingleOrDefaultAsync(item => item.EmployeeId == employee.Id, cancellationToken);

        employee.SetStatus(Status.Inactive);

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

        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
