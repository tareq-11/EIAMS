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

namespace Application.Employees.Return;

internal sealed class ReturnEmployeeCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : ICommandHandler<ReturnEmployeeCommand>
{
    public Task<Result> Handle(ReturnEmployeeCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                await applicationLock.AcquireAsync($"employee-lifecycle:{command.EmployeeId}", ct);
                return await ReturnAsync(command, ct);
            },
            cancellationToken);

    private async Task<Result> ReturnAsync(
        ReturnEmployeeCommand command,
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

        if (employee.Status != Status.Inactive)
        {
            return Result.Failure(EmployeeErrors.CannotReturnActiveEmployee);
        }

        // Reuse the same records and link; no new employee or user is created.
        User? linkedUser = await context.Users
            .SingleOrDefaultAsync(item => item.EmployeeId == employee.Id, cancellationToken);

        employee.SetStatus(Status.Active);

        if (linkedUser is not null && linkedUser.Status == UserStatus.Suspended)
        {
            linkedUser.SetStatus(UserStatus.Active);
        }

        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
