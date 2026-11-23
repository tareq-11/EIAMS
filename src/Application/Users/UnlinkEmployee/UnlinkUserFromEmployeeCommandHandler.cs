using System.Text.Json;
using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.AuditLogs;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.UnlinkEmployee;

internal sealed class UnlinkUserFromEmployeeCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IAuditOperationContextAccessor auditContext)
    : ICommandHandler<UnlinkUserFromEmployeeCommand>
{
    public Task<Result> Handle(UnlinkUserFromEmployeeCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                await applicationLock.AcquireAsync(UserSessionLock.ForUser(command.UserId), ct);
                return await UnlinkAsync(command, ct);
            },
            cancellationToken);

    private async Task<Result> UnlinkAsync(
        UnlinkUserFromEmployeeCommand command,
        CancellationToken cancellationToken)
    {
        User? user = await context.Users
            .SingleOrDefaultAsync(candidate => candidate.Id == command.UserId, cancellationToken);

        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound(command.UserId));
        }

        if (user.EmployeeId != command.EmployeeId)
        {
            return Result.Failure(UserErrors.NotLinkedToEmployee);
        }

        Employee? employee = await context.Employees
            .SingleOrDefaultAsync(candidate => candidate.Id == command.EmployeeId, cancellationToken);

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

        if (employee.Status != Status.Inactive || user.Status != UserStatus.Suspended)
        {
            return Result.Failure(UserErrors.UnlinkPreconditionsNotMet);
        }

        user.UnlinkFromEmployee(command.EmployeeId);

        // State is written first; the synthetic audit header is queued for the second save
        // inside the same transaction, so an audit failure rolls the unlink back.
        await context.SaveChangesAsync(cancellationToken);

        auditContext.RecordSynthetic(new AuditSyntheticSubject(
            employee.Id,
            "Employee",
            userContext.UserId,
            AuditActions.Unlink,
            nameof(UnlinkUserFromEmployeeCommand),
            JsonSerializer.Serialize(new
            {
                userId = user.Id,
                employeeId = employee.Id,
                siteId = orgUnit.SiteId
            })));

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
