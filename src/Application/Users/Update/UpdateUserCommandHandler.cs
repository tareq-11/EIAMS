using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.Update;

internal sealed class UpdateUserCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService) : ICommandHandler<UpdateUserCommand>
{
    public Task<Result> Handle(UpdateUserCommand command, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(
            async ct =>
            {
                await applicationLock.AcquireAsync(UserSessionLock.ForUser(command.UserId), ct);
                return await UpdateAsync(command, ct);
            },
            cancellationToken);

    private async Task<Result> UpdateAsync(
        UpdateUserCommand command,
        CancellationToken cancellationToken)
    {
        Result authorization = await UserAdministrationAuthorization.EnsureEnterpriseAccessAsync(
            scopeAuthorizationService,
            userContext.UserId,
            PermissionCodes.Users.Manage,
            cancellationToken);

        if (authorization.IsFailure)
        {
            return authorization;
        }

        User? user = await context.Users.SingleOrDefaultAsync(
            item => item.Id == command.UserId,
            cancellationToken);

        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound(command.UserId));
        }

        if (user.RowVersion != command.ExpectedRowVersion)
        {
            return Result.Failure(UserErrors.RowVersionMismatch(
                command.UserId,
                command.ExpectedRowVersion,
                user.RowVersion));
        }

        string email = User.NormalizeEmail(command.Email);
        bool emailInUse = await context.Users.AnyAsync(
            item => item.Id != command.UserId && item.Email == email,
            cancellationToken);

        if (emailInUse)
        {
            return Result.Failure(UserErrors.EmailNotUnique);
        }

        // `username` is intentionally not assigned here: the login is immutable after
        // creation, so this operation cannot silently rename an account.
        user.UpdateProfile(email, user.Username, command.FirstName, command.LastName);

        // Two-way synchronisation (decision E7/E8): an e-mail change on a linked account is
        // written to the employee contact in the same SaveChanges, so the two never diverge.
        if (user.EmployeeId is Guid employeeId)
        {
            Domain.Employees.Employee? linkedEmployee = await context.Employees
                .SingleOrDefaultAsync(item => item.Id == employeeId, cancellationToken);

            bool employeeEmailInUse = await context.Employees.AnyAsync(
                item => item.Id != employeeId && item.Email == email, cancellationToken);

            if (employeeEmailInUse)
            {
                return Result.Failure(Domain.Employees.EmployeeErrors.EmailNotUnique);
            }

            linkedEmployee?.SyncEmailFromUser(email);
        }

        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}