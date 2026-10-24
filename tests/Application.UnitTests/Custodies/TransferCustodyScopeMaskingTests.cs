using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Recipients;
using Application.Custodies.Transfer;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.Custodies;
using Domain.CustodyHistories;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.Custodies;

/// <summary>
/// B11: a custody whose warehouse is outside the caller's scope must be indistinguishable from a
/// custody that does not exist - the same not-found error, the same status - so the response cannot
/// be used to probe for resources the caller may not see.
/// </summary>
public sealed class TransferCustodyScopeMaskingTests : BaseHandlerTest
{
    private static readonly DateTime OpenedAtUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowUtc = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Transfer_Should_ReturnNotFound_WhenCustodyIsOutsideCallerScope()
    {
        await using TestDbContext context = CreateDbContext();
        Guid custodyId = await SeedActiveCustodyAsync(context, Guid.NewGuid());

        Result result = await CreateHandler(context, authorized: false).Handle(
            CreateCommand(custodyId, expectedRowVersion: 1),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.NotFound");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Transfer_Should_ReturnTheSameError_ForOutOfScopeAndForMissingCustody()
    {
        await using TestDbContext context = CreateDbContext();
        Guid custodyId = await SeedActiveCustodyAsync(context, Guid.NewGuid());

        Result outOfScope = await CreateHandler(context, authorized: false).Handle(
            CreateCommand(custodyId, expectedRowVersion: 1),
            CancellationToken.None);

        Custody custody = await context.Custodies.SingleAsync(item => item.Id == custodyId);
        context.Custodies.Remove(custody);
        await context.SaveChangesAsync();

        Result missing = await CreateHandler(context, authorized: true).Handle(
            CreateCommand(custodyId, expectedRowVersion: 1),
            CancellationToken.None);

        outOfScope.IsFailure.ShouldBeTrue();
        missing.IsFailure.ShouldBeTrue();
        outOfScope.Error.Code.ShouldBe(missing.Error.Code);
        outOfScope.Error.Description.ShouldBe(missing.Error.Description);
        outOfScope.Error.Type.ShouldBe(missing.Error.Type);
        outOfScope.Error.ShouldBe(missing.Error);
    }

    [Fact]
    public async Task Transfer_Should_ReturnNotFound_WhenCustodyDoesNotExist()
    {
        await using TestDbContext context = CreateDbContext();

        Result result = await CreateHandler(context, authorized: true).Handle(
            CreateCommand(Guid.NewGuid(), expectedRowVersion: 1),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.NotFound");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Transfer_Should_CloseAndReopenCustody_WhenCallerHasScope()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        Guid custodyId = await SeedActiveCustodyAsync(context, warehouseId);
        var newHolderId = Guid.NewGuid();

        Result result = await CreateHandler(context, authorized: true).Handle(
            CreateCommand(custodyId, expectedRowVersion: 1, newHolderId),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        Custody closed = await context.Custodies.SingleAsync(item => item.Id == custodyId);
        closed.Status.ShouldBe(CustodyStatus.Closed);
        Custody opened = await context.Custodies.SingleAsync(item =>
            item.AssetId == closed.AssetId && item.Status == CustodyStatus.Active);
        opened.HolderType.ShouldBe(PartyType.Employee);
        opened.HolderId.ShouldBe(newHolderId);
        CustodyHistory history = await context.CustodyHistories.SingleAsync();
        history.CustodyId.ShouldBe(custodyId);
        history.FromStatus.ShouldBe(CustodyStatus.Active);
        history.ToStatus.ShouldBe(CustodyStatus.Closed);
    }

    [Fact]
    public async Task Transfer_Should_ReturnConflict_WhenRowVersionIsStale()
    {
        await using TestDbContext context = CreateDbContext();
        Guid custodyId = await SeedActiveCustodyAsync(context, Guid.NewGuid());

        Result result = await CreateHandler(context, authorized: true).Handle(
            CreateCommand(custodyId, expectedRowVersion: 99),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.RowVersionMismatch");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [Fact]
    public async Task Transfer_Should_ReturnNotActive_WhenCustodyIsClosed()
    {
        await using TestDbContext context = CreateDbContext();
        Guid custodyId = await SeedActiveCustodyAsync(context, Guid.NewGuid());
        Custody custody = await context.Custodies.SingleAsync(item => item.Id == custodyId);
        custody.Close(null, NowUtc).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        Result result = await CreateHandler(context, authorized: true).Handle(
            CreateCommand(custodyId, expectedRowVersion: custody.RowVersion),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.NotActive");
    }

    private static TransferCustodyCommand CreateCommand(
        Guid custodyId,
        int expectedRowVersion,
        Guid? newHolderId = null) => new(
        custodyId,
        CustodySubjectType.Asset,
        PartyType.Employee,
        newHolderId ?? Guid.NewGuid(),
        CustodyKind.Personal,
        expectedRowVersion,
        "Transfer to employee");

    private static async Task<Guid> SeedActiveCustodyAsync(TestDbContext context, Guid warehouseId)
    {
        var issueDocumentId = Guid.NewGuid();
        context.WarehouseDocuments.Add(WarehouseDocument.CreateDraft(
            issueDocumentId, warehouseId, DocumentType.Issue, $"ISS-{Guid.NewGuid():N}"));
        Custody custody = Custody.Open(
            Guid.NewGuid(),
            Guid.NewGuid(),
            PartyType.OrganizationalUnit,
            Guid.NewGuid(),
            CustodyKind.Operational,
            issueDocumentId,
            OpenedAtUtc).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();
        return custody.Id;
    }

    private static TransferCustodyCommandHandler CreateHandler(TestDbContext context, bool authorized)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(authorized);
        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(NowUtc);
        ICounterpartResolver counterpartResolver = Substitute.For<ICounterpartResolver>();
        counterpartResolver.ValidateForWriteAsync(
                Arg.Any<Guid>(), Arg.Any<PartyType>(), Arg.Any<Guid>(), Arg.Any<CustodyKind?>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success<CounterpartResolution>(new CounterpartResolution(
                PartyType.Employee, Guid.NewGuid(), "Employee", null, Status.Active)));

        return new TransferCustodyCommandHandler(
            context, userContext, authorization, counterpartResolver, dateTimeProvider);
    }
}
