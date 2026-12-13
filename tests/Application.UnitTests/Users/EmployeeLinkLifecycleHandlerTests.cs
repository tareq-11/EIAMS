using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Employees.Depart;
using Application.Employees.Return;
using Application.Employees.SetStatus;
using Application.UnitTests.Abstractions;
using Application.Users.LinkEmployee;
using Application.Users.UnlinkEmployee;
using Domain.AuditLogs;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Sites;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;

namespace Application.UnitTests.Users;

public sealed class EmployeeLinkLifecycleHandlerTests : BaseHandlerTest
{
    private sealed record Seed(
        TestDbContext Context,
        Guid SiteId,
        Guid EmployeeId,
        Guid UserId,
        Employee Employee,
        User User);

    private static async Task<Seed> SeedAsync(
        Status employeeStatus = Status.Active,
        UserStatus userStatus = UserStatus.Active,
        bool link = true,
        string? employeeEmail = null,
        string userEmail = "user@example.com")
    {
#pragma warning disable CA2000 // Ownership is transferred to the caller through the Seed record.
        TestDbContext context = CreateDbContext();
#pragma warning restore CA2000
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..12];

        context.Organizations.Add(Organization.Create(organizationId, "Organization", $"ORG-{suffix}"));
        context.Sites.Add(Site.Create(siteId, organizationId, "Site", $"S-{suffix}", null));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            unitId, siteId, null, "Unit", $"OU-{suffix}", OrganizationalUnitType.Department));

        var employee = Employee.Create(
            employeeId, unitId, "Employee", $"EMP-{suffix}", null, employeeEmail, "+963931234567");
        employee.SetStatus(employeeStatus);

        var user = User.Create(userId, userEmail, "User", "Test", "hash");
        if (link)
        {
            user.LinkToEmployee(employeeId);
        }

        user.SetStatus(userStatus);

        context.Employees.Add(employee);
        context.Users.Add(user);
        await context.SaveChangesAsync();

        return new Seed(context, siteId, employeeId, userId, employee, user);
    }

    private static IUserContext CreateUserContext()
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        return userContext;
    }

    private static IScopeAuthorizationService CreateAuthorization(bool authorized)
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<ScopeType>(),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(authorized));
        authorization.CanAccessOrganizationalUnitAsync(
                Arg.Any<Guid>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(authorized));
        return authorization;
    }

    private static IDateTimeProvider CreateClock() => Substitute.For<IDateTimeProvider>();

    private static IDateTimeProvider CreateClock(DateTime utcNow)
    {
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(utcNow);
        return clock;
    }

    private static SetEmployeeStatusCommandHandler CreateSetStatusHandler(
        Seed seed,
        IDateTimeProvider? clock = null,
        IApplicationTransaction? transaction = null,
        IApplicationLock? applicationLock = null,
        bool authorized = true) =>
        new(
            seed.Context,
            transaction ?? CreatePassthroughTransaction(),
            applicationLock ?? CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(authorized),
            clock ?? CreateClock());

    /// <summary>
    /// The Infrastructure interceptor materialises queued synthetic subjects as AuditLog rows at
    /// SaveChanges. An in-memory unit test has no interceptor, so this double performs exactly
    /// that translation and lets the rows be asserted through IApplicationDbContext.AuditLogs.
    /// </summary>
    private static IAuditOperationContextAccessor CreateAuditWriter(TestDbContext context)
    {
        IAuditOperationContextAccessor audit = Substitute.For<IAuditOperationContextAccessor>();
        audit.When(accessor => accessor.RecordSynthetic(Arg.Any<AuditSyntheticSubject>()))
            .Do(call =>
            {
                AuditSyntheticSubject subject = call.Arg<AuditSyntheticSubject>();
                Result<AuditLog> created = AuditLog.Create(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    subject.UserId,
                    subject.EntityType,
                    subject.EntityId,
                    null,
                    null,
                    subject.Action,
                    subject.CommandName,
                    subject.Summary,
                    null,
                    DateTime.UtcNow);
                created.IsSuccess.ShouldBeTrue(created.Error.Description);
                context.AuditLogs.Add(created.Value);
            });
        return audit;
    }

    private static AuditLog CreateUnlinkAudit(Guid employeeId)
    {
        Result<AuditLog> created = AuditLog.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            "Employee",
            employeeId,
            null,
            null,
            AuditActions.Unlink,
            null,
            null,
            null,
            DateTime.UtcNow);
        created.IsSuccess.ShouldBeTrue(created.Error.Description);
        return created.Value;
    }

    // ---- LDR-04 and permanent re-link ban (item 2) -------------------------------

    [Fact]
    public async Task Link_Should_RejectASecondLink()
    {
        Seed seed = await SeedAsync();
        var handler = new LinkUserToEmployeeCommandHandler(
            seed.Context, CreateUserContext(), CreateAuthorization(true));

        Result result = await handler.Handle(
            new LinkUserToEmployeeCommand(seed.UserId, Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.AlreadyLinkedToEmployee);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Link_Should_RejectAfterAnUnlinkAuditRowExists()
    {
        Seed seed = await SeedAsync(link: false);
        seed.Context.AuditLogs.Add(CreateUnlinkAudit(seed.EmployeeId));
        await seed.Context.SaveChangesAsync();
        var handler = new LinkUserToEmployeeCommandHandler(
            seed.Context, CreateUserContext(), CreateAuthorization(true));

        Result result = await handler.Handle(
            new LinkUserToEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.EmployeeRelinkForbidden);
        seed.User.EmployeeId.ShouldBeNull();
    }

    [Fact]
    public async Task Link_Should_SyncEmployeeEmailToUser()
    {
        Seed seed = await SeedAsync(link: false, employeeEmail: "employee@example.com");
        var handler = new LinkUserToEmployeeCommandHandler(
            seed.Context, CreateUserContext(), CreateAuthorization(true));

        Result result = await handler.Handle(
            new LinkUserToEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
        seed.User.Email.ShouldBe("employee@example.com");
        seed.Employee.Email.ShouldBe("employee@example.com");
    }

    [Fact]
    public async Task Link_Should_AdoptTheUserEmailWhenTheEmployeeHasNone()
    {
        Seed seed = await SeedAsync(link: false, employeeEmail: null);
        var handler = new LinkUserToEmployeeCommandHandler(
            seed.Context, CreateUserContext(), CreateAuthorization(true));

        Result result = await handler.Handle(
            new LinkUserToEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.Employee.Email.ShouldBe("user@example.com");
        seed.User.Email.ShouldBe("user@example.com");
    }

    // ---- Unlink (item 3) --------------------------------------------------------

    [Fact]
    public async Task Unlink_Should_ClearTheLinkAndWriteOneAuditLog()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        var handler = new UnlinkUserFromEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateAuditWriter(seed.Context));

        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.User.EmployeeId.ShouldBeNull();
        AuditLog audit = await seed.Context.AuditLogs.SingleAsync();
        audit.Action.ShouldBe(AuditActions.Unlink);
        audit.EntityType.ShouldBe("Employee");
        audit.EntityId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Unlink_Should_RejectWhenTheUserIsNotLinkedToThatEmployee()
    {
        Seed seed = await SeedAsync(
            employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended, link: false);
        var handler = new UnlinkUserFromEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateAuditWriter(seed.Context));

        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.NotLinkedToEmployee);
        (await seed.Context.AuditLogs.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Unlink_Should_RejectWhenTheEmployeeIsStillActive()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Active, userStatus: UserStatus.Suspended);
        var handler = new UnlinkUserFromEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateAuditWriter(seed.Context));

        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.UnlinkPreconditionsNotMet);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Unlink_Should_RejectWhenTheUserIsNotSuspended()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Active);
        var handler = new UnlinkUserFromEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateAuditWriter(seed.Context));

        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.UnlinkPreconditionsNotMet);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Unlink_Should_RejectAnOutOfSiteScopeCaller()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        var handler = new UnlinkUserFromEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(false),
            CreateAuditWriter(seed.Context));

        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(seed.UserId, seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.Forbidden);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    // ---- Departure and return (item 4) ------------------------------------------

    [Fact]
    public async Task Depart_Should_DeactivateTheEmployeeAndSuspendTheLinkedUser()
    {
        Seed seed = await SeedAsync();
        var handler = new DepartEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateClock());

        Result result = await handler.Handle(
            new DepartEmployeeCommand(seed.EmployeeId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.Employee.Status.ShouldBe(Status.Inactive);
        seed.User.Status.ShouldBe(UserStatus.Suspended);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Return_Should_ReactivateTheEmployeeAndTheLinkedUser()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        var handler = new ReturnEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true));

        Result result = await handler.Handle(
            new ReturnEmployeeCommand(seed.EmployeeId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.Employee.Status.ShouldBe(Status.Active);
        seed.User.Status.ShouldBe(UserStatus.Active);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task Depart_Should_RejectAnAlreadyInactiveEmployee()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        var handler = new DepartEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            CreateClock());

        Result result = await handler.Handle(
            new DepartEmployeeCommand(seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.CannotDepartInactiveEmployee);
        seed.User.Status.ShouldBe(UserStatus.Suspended);
    }

    [Fact]
    public async Task Return_Should_RejectAnAlreadyActiveEmployee()
    {
        Seed seed = await SeedAsync();
        var handler = new ReturnEmployeeCommandHandler(
            seed.Context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true));

        Result result = await handler.Handle(
            new ReturnEmployeeCommand(seed.EmployeeId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.CannotReturnActiveEmployee);
        seed.User.Status.ShouldBe(UserStatus.Active);
    }

    // ---- SetStatus parity with Depart/Return (BE-BUG-001) -------------------------

    [Fact]
    public async Task SetStatus_Inactive_Should_MatchDepart_SuspendLinkedUserAndRevokeActiveTokens()
    {
        Seed seed = await SeedAsync();
        DateTime now = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
        DateTime alreadyRevokedOn = now.AddMinutes(-30);
        var activeToken = RefreshToken.Create(
            Guid.NewGuid(), "hash:active-token", seed.UserId, now.AddDays(7), now.AddDays(-1));
        var alreadyRevokedToken = RefreshToken.Create(
            Guid.NewGuid(), "hash:revoked-token", seed.UserId, now.AddDays(7), now.AddDays(-1));
        alreadyRevokedToken.Revoke(alreadyRevokedOn);
        seed.Context.RefreshTokens.AddRange(activeToken, alreadyRevokedToken);
        await seed.Context.SaveChangesAsync();
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(seed, CreateClock(now));

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Inactive), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.Employee.Status.ShouldBe(Status.Inactive);
        seed.User.Status.ShouldBe(UserStatus.Suspended);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
        activeToken.RevokedOnUtc.ShouldBe(now);
        alreadyRevokedToken.RevokedOnUtc.ShouldBe(alreadyRevokedOn);
    }

    [Fact]
    public async Task SetStatus_Active_Should_MatchReturn_ReactivateEmployeeAndLinkedUser()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(seed);

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Active), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        seed.Employee.Status.ShouldBe(Status.Active);
        seed.User.Status.ShouldBe(UserStatus.Active);
        seed.User.EmployeeId.ShouldBe(seed.EmployeeId);
    }

    [Fact]
    public async Task SetStatus_Inactive_Should_RejectAnAlreadyInactiveEmployee()
    {
        Seed seed = await SeedAsync(employeeStatus: Status.Inactive, userStatus: UserStatus.Suspended);
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(seed);

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Inactive), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.CannotDepartInactiveEmployee);
        seed.User.Status.ShouldBe(UserStatus.Suspended);
    }

    [Fact]
    public async Task SetStatus_Active_Should_RejectAnAlreadyActiveEmployee()
    {
        Seed seed = await SeedAsync();
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(seed);

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Active), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.CannotReturnActiveEmployee);
        seed.User.Status.ShouldBe(UserStatus.Active);
    }

    [Fact]
    public async Task SetStatus_Should_ConcealAnOutOfScopeEmployeeAsNotFound()
    {
        Seed seed = await SeedAsync();
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(seed, authorized: false);

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Inactive), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(EmployeeErrors.NotFound(seed.EmployeeId));
        seed.Employee.Status.ShouldBe(Status.Active);
        seed.User.Status.ShouldBe(UserStatus.Active);
    }

    [Fact]
    public async Task SetStatus_Should_RunInsideTransactionWithTheEmployeeLifecycleLock()
    {
        Seed seed = await SeedAsync();
        IApplicationTransaction transaction = CreatePassthroughTransaction();
        IApplicationLock applicationLock = CreateApplicationLock();
        SetEmployeeStatusCommandHandler handler = CreateSetStatusHandler(
            seed, transaction: transaction, applicationLock: applicationLock);

        Result result = await handler.Handle(
            new SetEmployeeStatusCommand(seed.EmployeeId, Status.Inactive), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await transaction.Received(1).ExecuteAsync(
            Arg.Any<Func<CancellationToken, Task<Result>>>(), Arg.Any<CancellationToken>());
        await applicationLock.Received(1).AcquireAsync(
            $"employee-lifecycle:{seed.EmployeeId}", Arg.Any<CancellationToken>());
    }
}
