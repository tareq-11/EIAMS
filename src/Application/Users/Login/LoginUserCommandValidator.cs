using Domain.Users;
using FluentValidation;

namespace Application.Users.Login;

internal sealed class LoginUserCommandValidator : AbstractValidator<LoginUserCommand>
{
    public LoginUserCommandValidator()
    {
        RuleFor(command => command.Username)
            .NotEmpty()
            .MaximumLength(100)
            // Keep malformed credential inputs on the same generic authentication failure path;
            // the domain shape rule is enforced for persisted usernames at create/update/recovery.
            .Must(username => username is not null && User.NormalizeUsername(username).All(character => character <= '\u007F'))
            .WithMessage("Username must contain ASCII characters only.")
            .Must(username => username is not null && User.NormalizeUsername(username).Length <= LoginFailurePairKey.MaximumUsernameLength)
            .WithMessage("Username is too long after normalization.");

        RuleFor(command => command.Password)
            .NotEmpty()
            // Unified 8..128 rule, mirrored by the frontend login schema (D-AUTH-01, item #2).
            .MinimumLength(8)
            .MaximumLength(128);
    }
}
