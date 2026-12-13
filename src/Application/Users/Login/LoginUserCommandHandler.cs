using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Users.GetSession;
using System.Data.Common;
using Domain.AuditLogs;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.Users.Login;

internal sealed class LoginUserCommandHandler(
    IApplicationDbContext context,
    IApplicationTransaction transaction,
    IApplicationLock applicationLock,
    IPasswordHasher passwordHasher,
    ITokenProvider tokenProvider,
    IDateTimeProvider dateTimeProvider,
    IAuditOperationContextAccessor auditContext,
    IQueryHandler<GetUserSessionQuery, UserSessionResponse> sessionHandler,
    IOptions<LoginFailureProtectionOptions> loginFailureOptions,
    ILogger<LoginUserCommandHandler> logger) : ICommandHandler<LoginUserCommand, AccessTokensResponse>
{
    // A syntactically valid PBKDF2-SHA512 hash used only to equalize the work performed for an
    // unknown account and a wrong password. It is not a credential and cannot authenticate a user.
    private const string DummyPasswordHash =
        "0000000000000000000000000000000000000000000000000000000000000000-" +
        "00000000000000000000000000000000";

    public async Task<Result<AccessTokensResponse>> Handle(LoginUserCommand command, CancellationToken cancellationToken)
    {
        try
        {
            string username = User.NormalizeUsername(command.Username);
            Result<string> pairKeyResult = LoginFailurePairKey.Create(username, command.TrustedClientIp);
            if (pairKeyResult.IsFailure)
            {
                return Result.Failure<AccessTokensResponse>(pairKeyResult.Error);
            }

            string pairKey = pairKeyResult.Value;
            long phaseStartedAt = LoginMetrics.Start();
            // Username is the sole authentication identifier. Email remains profile/contact data
            // and is deliberately never consulted by this credential lookup.
            LoginCredentialSnapshot? credentials = await context.Users
                .AsNoTracking()
                .Where(user => user.Username == username)
                .Select(user => new LoginCredentialSnapshot(user.Id, user.PasswordHash))
                .FirstOrDefaultAsync(cancellationToken);
            LoginMetrics.Record("user_lookup", phaseStartedAt);

            // Always run expensive verification, including for unknown accounts and throttled pairs.
            phaseStartedAt = LoginMetrics.Start();
            bool verified = passwordHasher.Verify(command.Password, credentials?.PasswordHash ?? DummyPasswordHash);
            LoginMetrics.Record("password_verification", phaseStartedAt);

            Result<Result<AccessTokensResponse>> operation = await transaction.ExecuteAsync<Result<AccessTokensResponse>>(
                async ct =>
                {
                    LoginFailureProtectionOptions settings = loginFailureOptions.Value;
                    long lockStartedAt = LoginMetrics.Start();
                    await applicationLock.AcquireAsync($"security:login-failure:{pairKey}", ct);
                    LoginMetrics.Record("failure_pair_lock", lockStartedAt);

                    LoginFailureCounter? counter = await context.LoginFailureCounters
                        .SingleOrDefaultAsync(item => item.PairKey == pairKey, ct);
                    DateTime nowUtc = dateTimeProvider.UtcNow;
                    if (counter?.IsBlocked(nowUtc, settings.MaximumFailures) == true)
                    {
                        return Result.Success(Result.Failure<AccessTokensResponse>(UserErrors.NotFoundByUsername));
                    }

                    if (credentials is null || !verified)
                    {
                        if (counter is null)
                        {
                            context.LoginFailureCounters.Add(LoginFailureCounter.Start(
                                pairKey, nowUtc, settings.Window));
                        }
                        else
                        {
                            counter.RecordFailure(nowUtc, settings.Window);
                        }

                        // The outer Result is success so EfApplicationTransaction commits this
                        // state while the inner Result preserves the public generic login failure.
                        await context.SaveChangesAsync(ct);
                        return Result.Success(Result.Failure<AccessTokensResponse>(UserErrors.NotFoundByUsername));
                    }

                    long sessionLockStartedAt = LoginMetrics.Start();
                    await applicationLock.AcquireAsync(UserSessionLock.ForUser(credentials.UserId), ct);
                    LoginMetrics.Record("session_lock", sessionLockStartedAt);
                    Result<AccessTokensResponse> issued = await IssueTokensAsync(
                        credentials.UserId,
                        command.Password,
                        credentials.PasswordHash,
                        ct);

                    if (issued.IsSuccess && counter is not null)
                    {
                        context.LoginFailureCounters.Remove(counter);
                        await context.SaveChangesAsync(ct);
                    }
                    else if (issued.IsFailure && issued.Error == UserErrors.NotFoundByUsername)
                    {
                        DateTime failedAtUtc = dateTimeProvider.UtcNow;
                        if (counter is null)
                        {
                            context.LoginFailureCounters.Add(LoginFailureCounter.Start(
                                pairKey, failedAtUtc, settings.Window));
                        }
                        else
                        {
                            counter.RecordFailure(failedAtUtc, settings.Window);
                        }

                        await context.SaveChangesAsync(ct);
                    }

                    return Result.Success(issued);
                },
                cancellationToken);

            return operation.IsSuccess
                ? operation.Value
                : Result.Failure<AccessTokensResponse>(UserErrors.LoginProtectionUnavailable);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException)
        {
            logger.LogError(exception, "Persistent login failure protection could not be evaluated or updated.");
            return Result.Failure<AccessTokensResponse>(UserErrors.LoginProtectionUnavailable);
        }
    }

    private async Task<Result<AccessTokensResponse>> IssueTokensAsync(
        Guid userId,
        string password,
        string previouslyVerifiedPasswordHash,
        CancellationToken cancellationToken)
    {
        long phaseStartedAt = LoginMetrics.Start();
        User? user = await context.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == userId,
            cancellationToken);
        LoginMetrics.Record("user_recheck", phaseStartedAt);

        if (user is null)
        {
            return Result.Failure<AccessTokensResponse>(UserErrors.NotFoundByUsername);
        }

        if (user.Status == UserStatus.Suspended)
        {
            return Result.Failure<AccessTokensResponse>(UserErrors.Suspended);
        }

        if (!string.Equals(user.PasswordHash, previouslyVerifiedPasswordHash, StringComparison.Ordinal) &&
            !VerifyChangedPassword(password, user.PasswordHash))
        {
            return Result.Failure<AccessTokensResponse>(UserErrors.NotFoundByUsername);
        }

        if (passwordHasher.NeedsRehash(user.PasswordHash))
        {
            phaseStartedAt = LoginMetrics.Start();
            user.UpgradePasswordHash(passwordHasher.Hash(password));
            LoginMetrics.Record("password_rehash", phaseStartedAt);
        }

        Result<UserSessionResponse> sessionResult = await sessionHandler
            .Handle(new GetUserSessionQuery(user.Id), cancellationToken);
        if (sessionResult.IsFailure)
        {
            return Result.Failure<AccessTokensResponse>(sessionResult.Error);
        }

        phaseStartedAt = LoginMetrics.Start();
        string accessToken = tokenProvider.Create(user);
        string refreshToken = tokenProvider.GenerateRefreshToken();
        string tokenHash = tokenProvider.HashRefreshToken(refreshToken);
        DateTime nowUtc = dateTimeProvider.UtcNow;
        user.RecordSuccessfulLogin(nowUtc);

        var refreshTokenEntity = RefreshToken.Create(
            Guid.NewGuid(),
            tokenHash,
            user.Id,
            nowUtc.AddDays(RefreshTokenExpirationInDays),
            nowUtc);
        LoginMetrics.Record("token_issuance", phaseStartedAt);

        context.RefreshTokens.Add(refreshTokenEntity);

        auditContext.RecordSynthetic(new AuditSyntheticSubject(
            user.Id,
            "User",
            user.Id,
            AuditActions.Authenticate,
            nameof(LoginUserCommand),
            null));

        phaseStartedAt = LoginMetrics.Start();
        await context.SaveChangesAsync(cancellationToken);
        LoginMetrics.Record("persistence", phaseStartedAt);

        return new AccessTokensResponse(accessToken, refreshToken, user.Id, sessionResult.Value);
    }

    private bool VerifyChangedPassword(string password, string passwordHash)
    {
        long phaseStartedAt = LoginMetrics.Start();
        bool verified = passwordHasher.Verify(password, passwordHash);
        LoginMetrics.Record("password_reverification", phaseStartedAt);
        return verified;
    }

    private const int RefreshTokenExpirationInDays = 7;

    private sealed record LoginCredentialSnapshot(Guid UserId, string PasswordHash);
}
