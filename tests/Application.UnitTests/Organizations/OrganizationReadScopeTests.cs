using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.ExternalParties;
using Application.ExternalParties.GetById;
using Application.ExternalParties.GetList;
using Application.Organizations.GetById;
using Application.Organizations.GetList;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.ExternalParties;
using Domain.Organizations;
using Domain.Sites;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using OrganizationByIdResponse = Application.Organizations.GetById.OrganizationResponse;
using OrganizationListResponse = Application.Organizations.GetList.OrganizationResponse;

namespace Application.UnitTests.Organizations;

public sealed class OrganizationReadScopeTests : BaseHandlerTest
{
    private sealed record Fixture(
        TestDbContext Context,
        IScopeAuthorizationService Authorization,
        IUserContext UserContext,
        Guid InScopeOrganizationId,
        Guid OutOfScopeOrganizationId,
        Guid ExternalPartyId);

    private static async Task<Fixture> SeedAsync(ScopeType scopeType)
    {
#pragma warning disable CA2000 // Ownership is transferred to the caller through the Fixture record.
        TestDbContext context = CreateDbContext();
#pragma warning restore CA2000
        var inOrgId = Guid.NewGuid();
        var outOrgId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        var externalPartyId = Guid.NewGuid();
        context.Organizations.Add(Organization.Create(inOrgId, "In scope org", "IN-001"));
        context.Organizations.Add(Organization.Create(outOrgId, "Out of scope org", "OUT-001"));
        context.Sites.Add(Site.Create(siteId, inOrgId, "Site", "SITE-001", null));
        context.ExternalParties.Add(ExternalParty.Create(externalPartyId, "طرف خارجي", "EXT-001", null, null));
        await context.SaveChangesAsync();

        var userId = Guid.NewGuid();
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(userId);

        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(scopeType == ScopeType.Enterprise));
        authorization.GetUserAssignmentAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UserAuthorizationAssignment?>(new UserAuthorizationAssignment(
                Guid.NewGuid(),
                userId,
                Guid.NewGuid(),
                scopeType,
                scopeType == ScopeType.Enterprise ? null : siteId)));

        return new Fixture(context, authorization, userContext, inOrgId, outOrgId, externalPartyId);
    }

    [Theory]
    [InlineData(ScopeType.Enterprise, 2)]
    [InlineData(ScopeType.Site, 1)]
    public async Task OrganizationList_ReturnsOnlyOrganizationsInScope(ScopeType scopeType, int expectedCount)
    {
        Fixture fixture = await SeedAsync(scopeType);
        var handler = new GetOrganizationsQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization);

        Result<PagedResult<OrganizationListResponse>> result = await handler.Handle(
            new GetOrganizationsQuery(null, 1, 20), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Count.ShouldBe(expectedCount);
        if (scopeType == ScopeType.Site)
        {
            result.Value.Items.Select(item => item.Id).ShouldBe([fixture.InScopeOrganizationId]);
        }
    }

    [Fact]
    public async Task OrganizationById_OutOfScope_IsConcealedAsNotFound()
    {
        Fixture fixture = await SeedAsync(ScopeType.Site);
        var handler = new GetOrganizationByIdQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization, CreateCache());

        Result<OrganizationByIdResponse> result = await handler.Handle(
            new GetOrganizationByIdQuery(fixture.OutOfScopeOrganizationId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationErrors.NotFound(fixture.OutOfScopeOrganizationId));
    }

    [Fact]
    public async Task OrganizationById_InScope_ReturnsTheRecord()
    {
        Fixture fixture = await SeedAsync(ScopeType.Site);
        var handler = new GetOrganizationByIdQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization, CreateCache());

        Result<OrganizationByIdResponse> result = await handler.Handle(
            new GetOrganizationByIdQuery(fixture.InScopeOrganizationId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(fixture.InScopeOrganizationId);
    }

    [Fact]
    public async Task ExternalPartyList_IsEmptyForSiteScopedCaller()
    {
        Fixture fixture = await SeedAsync(ScopeType.Site);
        var handler = new GetExternalPartiesQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization);

        Result<PagedResult<ExternalPartyResponse>> result = await handler.Handle(
            new GetExternalPartiesQuery(null, null, 1, 20), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExternalPartyById_OutOfScope_IsConcealedAsNotFound()
    {
        Fixture fixture = await SeedAsync(ScopeType.Site);
        var handler = new GetExternalPartyByIdQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization);

        Result<ExternalPartyResponse> result = await handler.Handle(
            new GetExternalPartyByIdQuery(fixture.ExternalPartyId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(ExternalPartyErrors.NotFound(fixture.ExternalPartyId));
    }

    [Fact]
    public async Task ExternalPartyById_EnterpriseScope_ReturnsTheRecord()
    {
        Fixture fixture = await SeedAsync(ScopeType.Enterprise);
        var handler = new GetExternalPartyByIdQueryHandler(
            fixture.Context, fixture.UserContext, fixture.Authorization);

        Result<ExternalPartyResponse> result = await handler.Handle(
            new GetExternalPartyByIdQuery(fixture.ExternalPartyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(fixture.ExternalPartyId);
    }
}
