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

namespace Application.Users.LinkEmployee;

internal sealed class LinkUserToEmployeeCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : ICommandHandler<LinkUserToEmployeeCommand>
{
    public async Task<Result> Handle(LinkUserToEmployeeCommand command, CancellationToken cancellationToken)
    {
        User? user = await context.Users
            .SingleOrDefaultAsync(candidate => candidate.Id == command.UserId, cancellationToken);

        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound(command.UserId));
        }

        // LDR-04 (application guard): the domain also rejects a second link, but reporting it
        // here keeps the HTTP surface a normal conflict instead of an unhandled exception.
        if (user.EmployeeId.HasValue)
        {
            return Result.Failure(UserErrors.AlreadyLinkedToEmployee);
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
            return Result.Failure(UserErrors.Unauthorized());
        }

        bool alreadyLinked = await context.Users.AnyAsync(
            candidate => candidate.Id != command.UserId && candidate.EmployeeId == command.EmployeeId,
            cancellationToken);

        if (alreadyLinked)
        {
            return Result.Failure(UserErrors.EmployeeAlreadyLinked);
        }

        // Permanent re-link ban. The unlink handler writes one append-only AuditLog row whose
        // subject is (Employee, EmployeeId, Unlink); the audit table is immutable, so this
        // structured query is a reliable tombstone without a second table or a new migration.
        bool permanentlyUnlinked = await context.AuditLogs.AnyAsync(
            audit => audit.Action == AuditActions.Unlink &&
                     audit.EntityType == "Employee" &&
                     audit.EntityId == command.EmployeeId,
            cancellationToken);

        if (permanentlyUnlinked)
        {
            return Result.Failure(UserErrors.EmployeeRelinkForbidden);
        }

        // Two-way synchronisation at link time (decision E7/G1): whoever already carries an
        // e-mail wins, and the other side adopts it in the SAME SaveChanges as the link.
        string? employeeEmail = EmployeeContactRules.NormalizeEmail(employee.Email);
        if (employeeEmail is not null)
        {
            bool userEmailInUse = await context.Users.AnyAsync(
                candidate => candidate.Id != user.Id && candidate.Email == employeeEmail,
                cancellationToken);

            if (userEmailInUse)
            {
                return Result.Failure(UserErrors.EmailNotUnique);
            }
        }
        else if (!string.IsNullOrWhiteSpace(user.Email))
        {
            bool employeeEmailInUse = await context.Employees.AnyAsync(
                candidate => candidate.Id != employee.Id && candidate.Email == user.Email,
                cancellationToken);

            if (employeeEmailInUse)
            {
                return Result.Failure(EmployeeErrors.EmailNotUnique);
            }
        }

        user.LinkToEmployee(command.EmployeeId);

        if (employeeEmail is not null)
        {
            user.SyncEmailFromEmployee(employeeEmail);
        }
        else if (!string.IsNullOrWhiteSpace(user.Email))
        {
            employee.SyncEmailFromUser(user.Email);
        }

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
