using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.OrganizationalUnits.Create;
using Application.OrganizationalUnits.GetList;
using Application.OrganizationalUnits.Update;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Sites;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.OrganizationalUnits;

public sealed class OrganizationalUnitHierarchyTests : BaseHandlerTest
{
    private const string ArabicSector = "قطاع";
    private const string ArabicDirectorate = "مديرية";
    private const string ArabicDepartment = "إدارة";
    private const string ArabicOffice = "مكتب";

    [Fact]
    public async Task Create_Should_Reject_An_Unapproved_Unit_Type()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, null, "Unit", "CODE-1", "Department");

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.UnitTypeNotSupported("Department"));
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Create_Should_Reject_A_Parent_With_The_Same_Type()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Department));
        await context.SaveChangesAsync();
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, parentId, "Child", "C-1", ArabicDepartment);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentTypeNotHigher(OrganizationalUnitType.Department, OrganizationalUnitType.Department));
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Create_Should_Reject_A_Parent_That_Is_Lower_Than_The_Child()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Office));
        await context.SaveChangesAsync();
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, parentId, "Child", "C-1", ArabicSector);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentTypeNotHigher(OrganizationalUnitType.Office, OrganizationalUnitType.Sector));
    }

    [Fact]
    public async Task Create_Should_Reject_A_Parent_From_Another_Site()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        Guid otherSiteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, otherSiteId, null, "Parent", "P-1", OrganizationalUnitType.Sector));
        await context.SaveChangesAsync();
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, parentId, "Child", "C-1", ArabicOffice);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentInDifferentSite(parentId));
    }

    [Fact]
    public async Task Create_Should_Accept_A_Higher_Parent_And_Allow_Skipped_Levels()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Sector));
        await context.SaveChangesAsync();
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, parentId, "Child", "C-1", ArabicOffice);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(2);
    }

    [Theory]
    [InlineData(ArabicSector)]
    [InlineData(ArabicDirectorate)]
    [InlineData(ArabicDepartment)]
    [InlineData("قسم")]
    [InlineData("شعبة")]
    [InlineData(ArabicOffice)]
    public async Task Create_Should_Accept_A_Root_Of_Any_Approved_Type(string arabicType)
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        CreateOrganizationalUnitCommandHandler handler = CreateHandler(context);
        var command = new CreateOrganizationalUnitCommand(siteId, null, "Root", "R-1", arabicType);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Update_Should_Reject_A_Type_That_Is_Not_Lower_Than_The_Direct_Parent()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Sector));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(unitId, siteId, parentId, "Unit", "U-1", OrganizationalUnitType.Directorate));
        await context.SaveChangesAsync();
        UpdateOrganizationalUnitCommandHandler handler = CreateUpdateHandler(context);
        var command = new UpdateOrganizationalUnitCommand(unitId, "Unit", ArabicSector);

        Result result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentTypeNotHigher(OrganizationalUnitType.Sector, OrganizationalUnitType.Sector));
    }

    [Fact]
    public async Task Update_Should_Reject_A_Type_That_Conflicts_With_The_Direct_Children()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Sector));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(unitId, siteId, parentId, "Unit", "U-1", OrganizationalUnitType.Directorate));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(childId, siteId, unitId, "Child", "C-1", OrganizationalUnitType.Office));
        await context.SaveChangesAsync();
        UpdateOrganizationalUnitCommandHandler handler = CreateUpdateHandler(context);
        var command = new UpdateOrganizationalUnitCommand(unitId, "Unit", ArabicOffice);

        Result result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.TypeChangeNotCompatible(OrganizationalUnitType.Office, OrganizationalUnitType.Office));
    }

    [Fact]
    public async Task Update_Should_Accept_A_Compatible_Type_Change()
    {
        await using TestDbContext context = CreateDbContext();
        Guid siteId = await SeedSiteAsync(context);
        var parentId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(parentId, siteId, null, "Parent", "P-1", OrganizationalUnitType.Sector));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(unitId, siteId, parentId, "Unit", "U-1", OrganizationalUnitType.Directorate));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(childId, siteId, unitId, "Child", "C-1", OrganizationalUnitType.Office));
        await context.SaveChangesAsync();
        UpdateOrganizationalUnitCommandHandler handler = CreateUpdateHandler(context);
        var command = new UpdateOrganizationalUnitCommand(unitId, "Renamed", ArabicDepartment);

        Result result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        OrganizationalUnit stored = await context.OrganizationalUnits.SingleAsync(u => u.Id == unitId);
        stored.UnitType.ShouldBe(OrganizationalUnitType.Department);
    }

    [Fact]
    public void The_Wire_Contracts_Should_Keep_UnitType_As_Text()
    {
        typeof(CreateOrganizationalUnitCommand).GetProperty("UnitType")!.PropertyType.ShouldBe(typeof(string));
        typeof(UpdateOrganizationalUnitCommand).GetProperty("UnitType")!.PropertyType.ShouldBe(typeof(string));
        typeof(OrganizationalUnitResponse).GetProperty("UnitType")!.PropertyType.ShouldBe(typeof(string));
    }

    [Fact]
    public void The_Update_Contract_Should_Not_Expose_Site_Or_Parent()
    {
        string[] names = typeof(UpdateOrganizationalUnitCommand).GetProperties().Select(property => property.Name).ToArray();

        names.ShouldNotContain("SiteId");
        names.ShouldNotContain("ParentId");
    }

    private static CreateOrganizationalUnitCommandHandler CreateHandler(TestDbContext context)
    {
        return new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            CreateUserContext(),
            CreateAuthorization(true),
            Substitute.For<IDatabaseExceptionClassifier>());
    }

    private static UpdateOrganizationalUnitCommandHandler CreateUpdateHandler(TestDbContext context)
    {
        return new UpdateOrganizationalUnitCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true));
    }

    private static async Task<Guid> SeedSiteAsync(TestDbContext context)
    {
        var siteId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        context.Organizations.Add(Organization.Create(
            organizationId,
            "Organization",
            $"ORG-{Guid.NewGuid():N}"[..8]));
        context.Sites.Add(Site.Create(
            siteId,
            organizationId,
            "Site",
            $"SITE-{Guid.NewGuid():N}"[..8],
            null));
        await context.SaveChangesAsync();
        return siteId;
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
}
