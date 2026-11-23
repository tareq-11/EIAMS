using SharedKernel;

namespace Domain.Users;

public static class UserErrors
{
    public static Error NotFound(Guid userId) => Error.NotFound(
        "Users.NotFound",
        $"The user with the Id = '{userId}' was not found");

    public static readonly Error NotFoundByUsername = Error.NotFound(
        "Users.NotFound",
        "The user with the specified username was not found");

    public static readonly Error LoginProtectionUnavailable = Error.Unavailable(
        "Users.LoginUnavailable",
        "Authentication is temporarily unavailable.");

    public static Error Unauthorized() => Error.Forbidden(
        "Users.Unauthorized",
        "You are not authorized to perform this action.");

    public static readonly Error NotFoundByEmail = Error.NotFound(
        "Users.NotFoundByEmail",
        "The user with the specified email was not found");

    public static readonly Error EmailNotUnique = Error.Conflict(
        "Users.EmailNotUnique",
        "The provided email is not unique");

    /// <summary>
    /// A stale <c>expectedRowVersion</c>. Reported as a conflict so the client reloads
    /// the authoritative account and re-applies the change deliberately, rather than
    /// overwriting a concurrent edit or a suspension.
    /// </summary>
    public static Error RowVersionMismatch(Guid userId, int expectedRowVersion, int currentRowVersion) =>
        Error.Conflict(
            "Users.RowVersionMismatch",
            "The user account was modified by another request",
            new
            {
                user_id = userId,
                expected_row_version = expectedRowVersion,
                current_row_version = currentRowVersion
            });

    public static readonly Error UsernameNotUnique = Error.Conflict(
        "Users.UsernameNotUnique",
        "The provided username is already in use.");

    public static readonly Error AdministratorRecoveryUnavailable = Error.Forbidden(
        "Users.AdministratorRecoveryUnavailable",
        "Administrator recovery is unavailable.");

    public static readonly Error EmployeeAlreadyLinked = Error.Conflict(
        "Users.EmployeeAlreadyLinked",
        "The employee is already linked to another user account");

    /// <summary>
    /// LDR-04: an account may be linked at most once, even to the same employee again.
    /// </summary>
    public static readonly Error AlreadyLinkedToEmployee = Error.Conflict(
        "Users.AlreadyLinkedToEmployee",
        "The user is already linked to an employee; re-linking is not permitted.");

    public static readonly Error NotLinkedToEmployee = Error.Conflict(
        "Users.NotLinkedToEmployee",
        "The user is not linked to the specified employee.");

    /// <summary>
    /// Unlink is only legal after the employee has been deactivated AND the account suspended.
    /// </summary>
    public static readonly Error UnlinkPreconditionsNotMet = Error.Conflict(
        "Users.UnlinkPreconditionsNotMet",
        "Unlink requires an inactive employee and a suspended user account.");

    /// <summary>
    /// Permanent ban: once unlinked, that employee record can never be linked again.
    /// </summary>
    public static readonly Error EmployeeRelinkForbidden = Error.Conflict(
        "Users.EmployeeRelinkForbidden",
        "This employee was unlinked before and cannot be linked to any user again.");

    public static readonly Error Suspended = Error.Forbidden(
        "Users.Suspended",
        "The user account is suspended.");

    public static readonly Error AdministrationRequiresEnterpriseScope = Error.Forbidden(
        "Users.AdministrationRequiresEnterpriseScope",
        "User administration requires Enterprise scope.");

    public static readonly Error SelfSuspensionNotAllowed = Error.Conflict(
        "Users.SelfSuspensionNotAllowed",
        "You cannot suspend your own account.");

    public static readonly Error InvalidRefreshToken = Error.Problem(
        "Users.InvalidRefreshToken",
        "The provided refresh token is invalid or has expired");
}
