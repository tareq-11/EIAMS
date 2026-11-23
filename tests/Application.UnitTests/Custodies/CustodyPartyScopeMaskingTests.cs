using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Recipients;
using Application.Custodies.Assign;
using Application.Custodies.Transfer;
using Application.IssueTos.Upsert;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.Custodies;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Infrastructure.Recipients;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.Custodies;

/// <summary>
/// B13: a custody holder that is outside the caller's scope must be indistinguishable from a
/// holder that does not exist - the same error code, the same message, the same status - so the
/// response cannot be used to probe which employee ids exist. The other flows keep their own
/// outside-scope answer.
/// </summary>

public sealed class CustodyPartyScopeMaskingTests : BaseHandlerTest
{
    private static readonly DateTime OpenedAtUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowUtc = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Assign_Should_ReturnHolderNotFound_WhenEmployeeIsOutsideCallerScope()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (Guid assetId, _) = await SeedActiveOperationalCustodyAsync(context);
        var employeeId = Guid.NewGuid();
        // Act
        Result<Guid> result = await CreateAssignHandler(
                context,
                employeeInsideScope: false,
                ActivePartyLookupStatus.Active)
            .Handle(CreateAssignCommand(assetId, employeeId), CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.HolderNotFound");
        result.Error.Type.ShouldBe(ErrorType.Problem);
        result.Error.ShouldBe(CustodyErrors.HolderNotFound(PartyType.Employee, employeeId));
    }

    [Fact]
    public async Task Assign_Should_ReturnTheSameError_ForOutOfScopeEmployeeAndForMissingEmployee()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (Guid assetId, _) = await SeedActiveOperationalCustodyAsync(context);
        var outOfScopeEmployeeId = Guid.NewGuid();
        var missingEmployeeId = Guid.NewGuid();
        // Act
        Result<Guid> outOfScope = await CreateAssignHandler(
                context,
                employeeInsideScope: false,
                ActivePartyLookupStatus.Active)
            .Handle(CreateAssignCommand(assetId, outOfScopeEmployeeId), CancellationToken.None);
        Result<Guid> missing = await CreateAssignHandler(
                context,
                employeeInsideScope: false,
                ActivePartyLookupStatus.NotFound)
            .Handle(CreateAssignCommand(assetId, missingEmployeeId), CancellationToken.None);
        // Assert
        outOfScope.IsFailure.ShouldBeTrue();
        missing.IsFailure.ShouldBeTrue();
        outOfScope.Error.Code.ShouldBe(missing.Error.Code);
        outOfScope.Error.Description.ShouldBe(missing.Error.Description);
        outOfScope.Error.Type.ShouldBe(missing.Error.Type);
        DetailKeys(outOfScope.Error).ShouldBe(DetailKeys(missing.Error));
    }

    [Fact]
    public async Task Assign_Should_ReturnHolderNotFound_WhenTheEmployeeDoesNotExist()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (Guid assetId, _) = await SeedActiveOperationalCustodyAsync(context);
        var employeeId = Guid.NewGuid();
        // Act
        Result<Guid> result = await CreateAssignHandler(
                context,
                employeeInsideScope: true,
                ActivePartyLookupStatus.NotFound)
            .Handle(CreateAssignCommand(assetId, employeeId), CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(CustodyErrors.HolderNotFound(PartyType.Employee, employeeId));
    }

    [Fact]
    public async Task Assign_Should_ReturnHolderInactive_WhenTheEmployeeIsInScopeButInactive()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (Guid assetId, _) = await SeedActiveOperationalCustodyAsync(context);
        var employeeId = Guid.NewGuid();
        // Act
        Result<Guid> result = await CreateAssignHandler(
                context,
                employeeInsideScope: true,
                ActivePartyLookupStatus.Inactive)
            .Handle(CreateAssignCommand(assetId, employeeId), CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(CustodyErrors.HolderInactive(PartyType.Employee, employeeId));
    }

    [Fact]
    public async Task Assign_Should_NotTouchTheCustody_WhenTheEmployeeIsOutsideCallerScope()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (Guid assetId, Guid custodyId) = await SeedActiveOperationalCustodyAsync(context);
        // Act
        Result<Guid> result = await CreateAssignHandler(
                context,
                employeeInsideScope: false,
                ActivePartyLookupStatus.Active)
            .Handle(CreateAssignCommand(assetId, Guid.NewGuid()), CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        Custody custody = await context.Custodies.SingleAsync();
        custody.Id.ShouldBe(custodyId);
        custody.Status.ShouldBe(CustodyStatus.Active);
        (await context.Custodies.CountAsync()).ShouldBe(1);
        (await context.CustodyHistories.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Transfer_Should_ReturnHolderNotFound_WhenTheHolderIsOutsideCallerScope()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var employeeId = Guid.NewGuid();
        await SeedEmployeeAsync(context, employeeId, Status.Active);
        CounterpartResolver resolver = new(context, CreateScopeAuthorization(partyInsideScope: false));
        // Act
        Result<CounterpartResolution> result = await resolver.ValidateForWriteAsync(
            Guid.NewGuid(),
            PartyType.Employee,
            employeeId,
            CustodyKind.Personal,
            CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Custodies.HolderNotFound");
        result.Error.Type.ShouldBe(ErrorType.Problem);
        result.Error.ShouldBe(CustodyErrors.HolderNotFound(PartyType.Employee, employeeId));
    }

    [Fact]
    public async Task Transfer_Should_ReturnTheSameError_ForOutOfScopeHolderAndForMissingHolder()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var outOfScopeHolderId = Guid.NewGuid();
        var missingHolderId = Guid.NewGuid();
        await SeedEmployeeAsync(context, outOfScopeHolderId, Status.Active);
        CounterpartResolver resolver = new(context, CreateScopeAuthorization(partyInsideScope: false));
        // Act
        Result<CounterpartResolution> outOfScope = await resolver.ValidateForWriteAsync(
            Guid.NewGuid(),
            PartyType.Employee,
            outOfScopeHolderId,
            CustodyKind.Personal,
            CancellationToken.None);
        Result<CounterpartResolution> missing = await resolver.ValidateForWriteAsync(
            Guid.NewGuid(),
            PartyType.Employee,
            missingHolderId,
            CustodyKind.Personal,
            CancellationToken.None);
        // Assert
        outOfScope.IsFailure.ShouldBeTrue();
        missing.IsFailure.ShouldBeTrue();
        outOfScope.Error.Code.ShouldBe(missing.Error.Code);
        outOfScope.Error.Description.ShouldBe(missing.Error.Description);
        outOfScope.Error.Type.ShouldBe(missing.Error.Type);
        DetailKeys(outOfScope.Error).ShouldBe(DetailKeys(missing.Error));
    }

    [Fact]
    public async Task Transfer_Should_ReturnInactive_WhenTheHolderIsInScopeButInactive()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var employeeId = Guid.NewGuid();
        await SeedEmployeeAsync(context, employeeId, Status.Inactive);
        CounterpartResolver resolver = new(context, CreateScopeAuthorization(partyInsideScope: true));
        // Act
        Result<CounterpartResolution> result = await resolver.ValidateForWriteAsync(
            Guid.NewGuid(),
            PartyType.Employee,
            employeeId,
            CustodyKind.Personal,
            CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(CounterpartErrors.Inactive(PartyType.Employee, employeeId));
    }

    [Fact]
    public async Task Transfer_Should_ReturnTheHolder_WhenItIsInScopeAndActive()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var employeeId = Guid.NewGuid();
        await SeedEmployeeAsync(context, employeeId, Status.Active);
        CounterpartResolver resolver = new(context, CreateScopeAuthorization(partyInsideScope: true));
        // Act
        Result<CounterpartResolution> result = await resolver.ValidateForWriteAsync(
            Guid.NewGuid(),
            PartyType.Employee,
            employeeId,
            CustodyKind.Personal,
            CancellationToken.None);
        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(employeeId);
    }

    [Fact]
    public async Task Transfer_Should_SurfaceTheMaskedHolderError_AndNotTouchTheCustody()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        (_, Guid custodyId) = await SeedActiveOperationalCustodyAsync(context);
        var holderId = Guid.NewGuid();
        ICounterpartResolver counterpartResolver = Substitute.For<ICounterpartResolver>();
        counterpartResolver.ValidateForWriteAsync(
                Arg.Any<Guid>(), Arg.Any<PartyType>(), Arg.Any<Guid>(), Arg.Any<CustodyKind?>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Failure<CounterpartResolution>(
                CustodyErrors.HolderNotFound(PartyType.Employee, holderId)));
        // Act
        Result result = await CreateTransferHandler(context, counterpartResolver).Handle(
            new TransferCustodyCommand(
                custodyId,
                CustodySubjectType.Asset,
                PartyType.Employee,
                holderId,
                CustodyKind.Personal,
                1,
                "Transfer to employee"),
            CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(CustodyErrors.HolderNotFound(PartyType.Employee, holderId));
        Custody custody = await context.Custodies.SingleAsync();
        custody.Id.ShouldBe(custodyId);
        custody.Status.ShouldBe(CustodyStatus.Active);
        (await context.Custodies.CountAsync()).ShouldBe(1);
        (await context.CustodyHistories.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task UpsertIssueTo_Should_KeepTheForbiddenAnswer_WhenTheRecipientIsOutsideCallerScope()
    {
        // Arrange: the issue flow is not a custody write path, it keeps its own outside-scope answer.
        await using TestDbContext context = CreateDbContext();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Issue,
            $"DOC-{Guid.NewGuid():N}");
        context.WarehouseDocuments.Add(document);
        await context.SaveChangesAsync();
        var recipientId = Guid.NewGuid();
        // Act
        Result result = await CreateIssueToHandler(context, partyInsideScope: false).Handle(
            new UpsertIssueToCommand(
                document.Id,
                PartyType.Employee,
                recipientId,
                "Maintenance",
                document.RowVersion),
            CancellationToken.None);
        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("UserRoleScopes.ResourceOutsideScope");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        result.Error.ShouldBe(UserRoleScopeErrors.ResourceOutsideScope);
        (await context.IssueTos.CountAsync()).ShouldBe(0);
    }

    private static string[] DetailKeys(Error error) =>
        error.Details is null
            ? []
            : error.Details.GetType()
                .GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
    private static AssignAssetCustodyCommand CreateAssignCommand(Guid assetId, Guid employeeId) => new(
        assetId,
        employeeId,
        1,
        "Assign to employee");
    private static async Task<(Guid AssetId, Guid CustodyId)> SeedActiveOperationalCustodyAsync(
        TestDbContext context)
    {
        var issueDocumentId = Guid.NewGuid();
        context.WarehouseDocuments.Add(WarehouseDocument.CreateDraft(
            issueDocumentId, Guid.NewGuid(), DocumentType.Issue, $"ISS-{Guid.NewGuid():N}"));
        var assetId = Guid.NewGuid();
        Custody custody = Custody.Open(
            Guid.NewGuid(),
            assetId,
            PartyType.OrganizationalUnit,
            Guid.NewGuid(),
            CustodyKind.Operational,
            issueDocumentId,
            OpenedAtUtc).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();
        return (assetId, custody.Id);
    }

    private static async Task SeedEmployeeAsync(TestDbContext context, Guid employeeId, Status status)
    {
        var organizationalUnitId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            organizationalUnitId,
            Guid.NewGuid(),
            null,
            "Unit",
            $"OU-{Guid.NewGuid():N}"[..16], OrganizationalUnitType.Department));
        var employee = Employee.Create(employeeId, organizationalUnitId, "Holder", "EMP-1", null, null, "+963931234567");
        employee.SetStatus(status);
        context.Employees.Add(employee);
        await context.SaveChangesAsync();
    }

    private static AssignAssetCustodyCommandHandler CreateAssignHandler(
        TestDbContext context,
        bool employeeInsideScope,
        ActivePartyLookupStatus employeeStatus)
    {
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => callInfo.ArgAt<Func<CancellationToken, Task<Result<Guid>>>>(0)(
                callInfo.ArgAt<CancellationToken>(1)));
        IAssetKeyLock assetKeyLock = Substitute.For<IAssetKeyLock>();
        assetKeyLock.AcquireAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IActivePartyLookup partyLookup = Substitute.For<IActivePartyLookup>();
        partyLookup.GetStatusAsync(PartyType.Employee, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(employeeStatus);
        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(NowUtc);
        return new AssignAssetCustodyCommandHandler(
            context,
            transaction,
            assetKeyLock,
            userContext,
            CreateScopeAuthorization(employeeInsideScope),
            partyLookup,
            dateTimeProvider,
            Substitute.For<IDatabaseExceptionClassifier>());
    }

    private static TransferCustodyCommandHandler CreateTransferHandler(
        TestDbContext context,
        ICounterpartResolver counterpartResolver)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(NowUtc);
        return new TransferCustodyCommandHandler(
            context,
            userContext,
            CreateScopeAuthorization(partyInsideScope: true),
            counterpartResolver,
            dateTimeProvider);
    }

    private static UpsertIssueToCommandHandler CreateIssueToHandler(
        TestDbContext context,
        bool partyInsideScope)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IActivePartyLookup partyLookup = Substitute.For<IActivePartyLookup>();
        partyLookup.GetStatusAsync(
                Arg.Any<PartyType>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ActivePartyLookupStatus.Active);
        return new UpsertIssueToCommandHandler(
            context,
            userContext,
            CreateScopeAuthorization(partyInsideScope),
            partyLookup,
            Substitute.For<IDatabaseExceptionClassifier>());
    }

    private static IScopeAuthorizationService CreateScopeAuthorization(bool partyInsideScope)
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.CanAccessPartyAsync(
                Arg.Any<Guid>(), Arg.Any<PartyType>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(partyInsideScope);
        return authorization;
    }
}
