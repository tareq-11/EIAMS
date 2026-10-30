using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.WarehouseDocuments;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.Create;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

public sealed class CreateWarehouseDocumentIdempotencyModeTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_ShouldRejectMissingKey_WhenRequiredModeEnabled()
    {
        await using TestDbContext context = CreateDbContext();
        HandlerSetup setup = CreateHandler(context, requireKey: true);

        Result<Guid> result = await setup.Handler.Handle(
            new CreateWarehouseDocumentCommand(Guid.NewGuid(), DocumentType.Receiving), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("WarehouseDocuments.IdempotencyKeyRequired");
        await setup.Transaction.DidNotReceive().ExecuteAsync(
            Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(), Arg.Any<CancellationToken>());
        await setup.DraftFactory.DidNotReceive().CreateAsync(
            Arg.Any<Guid>(), Arg.Any<DocumentType>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ShouldPreserveKeylessCompatibility_WhenRequiredModeDisabled()
    {
        await using TestDbContext context = CreateDbContext();
        HandlerSetup setup = CreateHandler(context, requireKey: false);
        setup.Transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<Guid>>>>(0)(
                call.ArgAt<CancellationToken>(1)));
        setup.DraftFactory.CreateAsync(
                Arg.Any<Guid>(), Arg.Any<DocumentType>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Failure<WarehouseDocument>(Error.Problem("Test.Expected", "Expected test result."))));

        Result<Guid> result = await setup.Handler.Handle(
            new CreateWarehouseDocumentCommand(Guid.NewGuid(), DocumentType.Receiving), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Test.Expected");
        await setup.Transaction.Received(1).ExecuteAsync(
            Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(), Arg.Any<CancellationToken>());
        await setup.DraftFactory.Received(1).CreateAsync(
            Arg.Any<Guid>(), Arg.Any<DocumentType>(), Arg.Any<CancellationToken>());
    }

    private static HandlerSetup CreateHandler(TestDbContext context, bool requireKey)
    {
        var userId = Guid.NewGuid();
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(userId);
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(userId, PermissionCodes.WarehouseDocuments.Create, Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.CanAccessWarehouseAsync(userId, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        IWarehouseDocumentDraftFactory draftFactory = Substitute.For<IWarehouseDocumentDraftFactory>();
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        CreateWarehouseDocumentCommandHandler handler = new(
            context, userContext, authorization, draftFactory, transaction,
            Substitute.For<IIdempotencyService>(),
            Options.Create(new WarehouseDocumentIdempotencyOptions { RequireKey = requireKey }));
        return new HandlerSetup(handler, transaction, draftFactory);
    }

    private sealed record HandlerSetup(
        CreateWarehouseDocumentCommandHandler Handler,
        IApplicationTransaction Transaction,
        IWarehouseDocumentDraftFactory DraftFactory);
}
