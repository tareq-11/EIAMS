using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.OrganizationalUnits.Create;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Sites;
using FluentValidation.TestHelper;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.OrganizationalUnits;

public sealed class OrganizationalUnitCodeTests : BaseHandlerTest
{
    private const string ArabicCode = "وحدة-ادارية";

    [Fact]
    public void Create_Should_Trim_Code_And_Preserve_Case()
    {
        var unit = OrganizationalUnit.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Finance",
            "  Unit-A  ", OrganizationalUnitType.Department);

        unit.Code.ShouldBe("Unit-A");
    }

    [Fact]
    public void Create_Should_Accept_Arabic_Code_Without_Changes()
    {
        var unit = OrganizationalUnit.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Finance",
            ArabicCode,
            OrganizationalUnitType.Department);

        unit.Code.ShouldBe(ArabicCode);
    }

    [Fact]
    public void UpdateDetails_Should_Not_Change_Code()
    {
        var unit = OrganizationalUnit.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Finance",
            "UNIT-A",
            OrganizationalUnitType.Department);

        unit.UpdateDetails("Renamed", OrganizationalUnitType.Section);

        unit.Code.ShouldBe("UNIT-A");
    }

    [Fact]
    public void Validator_Should_Reject_Missing_Code()
    {
        var command = new CreateOrganizationalUnitCommand(
            Guid.NewGuid(),
            null,
            "Finance",
            "   ",
            "إدارة");

        TestValidationResult<CreateOrganizationalUnitCommand> result =
            new CreateOrganizationalUnitCommandValidator().TestValidate(command);

        result.ShouldHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public void Validator_Should_Reject_Code_Longer_Than_Twenty_Characters_After_Trim()
    {
        var command = new CreateOrganizationalUnitCommand(
            Guid.NewGuid(),
            null,
            "Finance",
            "  123456789012345678901  ",
            "إدارة");

        TestValidationResult<CreateOrganizationalUnitCommand> result =
            new CreateOrganizationalUnitCommandValidator().TestValidate(command);

        result.ShouldHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public void Validator_Should_Accept_Code_Of_Twenty_Characters_After_Trim()
    {
        var command = new CreateOrganizationalUnitCommand(
            Guid.NewGuid(),
            null,
            "Finance",
            "12345678901234567890",
            "إدارة");

        TestValidationResult<CreateOrganizationalUnitCommand> result =
            new CreateOrganizationalUnitCommandValidator().TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public void Validator_Should_Accept_Arabic_Code()
    {
        var command = new CreateOrganizationalUnitCommand(
            Guid.NewGuid(),
            null,
            "Finance",
            ArabicCode,
            "إدارة");

        TestValidationResult<CreateOrganizationalUnitCommand> result =
            new CreateOrganizationalUnitCommandValidator().TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public async Task Create_Should_Fail_When_Active_Unit_In_Same_Site_Already_Uses_The_Code()
    {
        await using TestDbContext context = CreateDbContext();
        var siteId = Guid.NewGuid();
        await SeedSiteAsync(context, siteId);
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            Guid.NewGuid(),
            siteId,
            null,
            "Existing",
            "UNIT-A",
            OrganizationalUnitType.Directorate));
        await context.SaveChangesAsync();

        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
        var command = new CreateOrganizationalUnitCommand(
            siteId,
            null,
            "Child",
            "UNIT-A",
            "إدارة");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.CodeNotUnique("UNIT-A"));
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Create_Should_Succeed_When_Another_Site_Already_Uses_The_Code()
    {
        await using TestDbContext context = CreateDbContext();
        var siteId = Guid.NewGuid();
        var otherSiteId = Guid.NewGuid();
        await SeedSiteAsync(context, siteId);
        await SeedSiteAsync(context, otherSiteId);
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            Guid.NewGuid(),
            siteId,
            null,
            "Existing",
            "UNIT-A",
            OrganizationalUnitType.Directorate));
        await context.SaveChangesAsync();

        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
        var command = new CreateOrganizationalUnitCommand(
            otherSiteId,
            null,
            "Child",
            "UNIT-A",
            "إدارة");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Create_Should_Treat_Code_Comparison_As_Case_Sensitive()
    {
        await using TestDbContext context = CreateDbContext();
        var siteId = Guid.NewGuid();
        await SeedSiteAsync(context, siteId);
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            Guid.NewGuid(),
            siteId,
            null,
            "Existing",
            "UNIT-A",
            OrganizationalUnitType.Directorate));
        await context.SaveChangesAsync();

        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
        var command = new CreateOrganizationalUnitCommand(
            siteId,
            null,
            "Child",
            "unit-a",
            "إدارة");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Create_Should_Reuse_The_Code_Of_An_Inactive_Unit()
    {
        await using TestDbContext context = CreateDbContext();
        var siteId = Guid.NewGuid();
        await SeedSiteAsync(context, siteId);
        var existing = OrganizationalUnit.Create(
            Guid.NewGuid(),
            siteId,
            null,
            "Existing",
            "UNIT-A",
            OrganizationalUnitType.Directorate);
        existing.SetStatus(Status.Inactive);
        context.OrganizationalUnits.Add(existing);
        await context.SaveChangesAsync();

        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
        var command = new CreateOrganizationalUnitCommand(
            siteId,
            null,
            "Child",
            "UNIT-A",
            "إدارة");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Create_Should_Persist_The_Trimmed_Code()
    {
        await using TestDbContext context = CreateDbContext();
        var siteId = Guid.NewGuid();
        await SeedSiteAsync(context, siteId);

        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
        var command = new CreateOrganizationalUnitCommand(
            siteId,
            null,
            "Child",
            "  UNIT-B  ",
            "إدارة");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        OrganizationalUnit stored = await context.OrganizationalUnits.SingleAsync(u => u.Id == result.Value);
        stored.Code.ShouldBe("UNIT-B");
    }

    private static async Task SeedSiteAsync(TestDbContext context, Guid siteId)
    {
        var organizationId = Guid.NewGuid();
        context.Organizations.Add(Organization.Create(
            organizationId,
            "Organization",
            $"ORG-{Guid.NewGuid():N}"[..12]));
        context.Sites.Add(Site.Create(
            siteId,
            organizationId,
            "Site",
            $"SITE-{Guid.NewGuid():N}"[..14],
            null));
        await context.SaveChangesAsync();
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
        return authorization;
    }
}
