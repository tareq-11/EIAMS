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

namespace Application.Employees.Update;

internal sealed class UpdateEmployeeCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService,
    IDatabaseExceptionClassifier databaseExceptionClassifier)
    : ICommandHandler<UpdateEmployeeCommand>
{
    public async Task<Result> Handle(UpdateEmployeeCommand command, CancellationToken cancellationToken)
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

        string? email = EmployeeContactRules.NormalizeEmail(command.Email);
        if (email is not null &&
            await context.Employees.AnyAsync(e => e.Id != employee.Id && e.Email == email, cancellationToken))
        {
            return Result.Failure(EmployeeErrors.EmailNotUnique);
        }

        // Two-way synchronisation (decision E7/E8): when a user is linked, the same SaveChanges
        // writes the employee contact change and the account e-mail change. A failure on either
        // side therefore rolls the whole operation back.
        User? linkedUser = await context.Users
            .SingleOrDefaultAsync(u => u.EmployeeId == employee.Id, cancellationToken);

        if (linkedUser is not null && email is not null &&
            await context.Users.AnyAsync(u => u.Id != linkedUser.Id && u.Email == email, cancellationToken))
        {
            return Result.Failure(EmployeeErrors.EmailNotUnique);
        }

        employee.UpdateDetails(command.FullName, command.JobTitle, email, command.Phone);

        // Clearing the employee e-mail is intentionally not propagated to a linked account whose
        // e-mail is a required field (the null/empty behaviour is an owner-deferred detail).
        if (linkedUser is not null && email is not null)
        {
            linkedUser.SyncEmailFromEmployee(email);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (databaseExceptionClassifier.IsUniqueConstraintViolation(exception, "ix_employees_email"))
        {
            return Result.Failure(EmployeeErrors.EmailNotUnique);
        }

        return Result.Success();
    }
}
