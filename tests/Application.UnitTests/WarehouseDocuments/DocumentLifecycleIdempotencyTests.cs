using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Idempotency;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Materials;
using Application.Abstractions.Posting;
using Application.Abstractions.Warehouses;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.Cancel;
using Application.WarehouseDocuments.Create;
using Application.WarehouseDocuments.Reject;
using Application.WarehouseDocuments.ReturnToDraft;
using Application.WarehouseDocuments.Submit;
using Domain.Common;
using Domain.Idempotency;
using Domain.WarehouseDocuments;
using Infrastructure.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSubstitute;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// BE-INF-BUG-006: submit / return-to-draft / reject / cancel bind the Idempotency-Key header
/// exactly like create/post (honor-when-present; RequireKey gate via
/// <see cref="WarehouseDocumentIdempotencyOptions"/>). Return/Reject/Cancel run against the real
/// <see cref="IdempotencyService"/> over the in-memory context; Submit uses a substituted service
/// returning a stored replay, mirroring CreateReversalIdempotencyTests, because a full valid
/// submit needs the catalog seed owned by DocumentLineProvenanceTests.
/// </summary>
public sealed class DocumentLifecycleIdempotencyTests : BaseHandlerTest
{
    // ---- Reject (real IdempotencyService) ----

    [Fact]
    public async Task Reject_Should_ReplaySameKey_WithoutReExecutingTransition()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context, d => d.Submit());
        var actor = Guid.NewGuid();
        RejectDocumentCommandHandler handler = CreateRejectHandler(context, actor, CreateRealIdempotencyService(context));
        var key = Guid.NewGuid();
        var command = new RejectDocumentCommand(document.Id, document.RowVersion, null, key);

        Result first = await handler.Handle(command, CancellationToken.None);
        int rowVersionAfterFirst = document.RowVersion;

        Result second = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.ShouldBeTrue();
        second.IsSuccess.ShouldBeTrue();
        document.DocumentStatus.ShouldBe(DocumentStatus.Rejected);
        document.RowVersion.ShouldBe(rowVersionAfterFirst);
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Reject_Should_ReturnKeyReused_WhenSameKeyUsedForDifferentDocument()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument first = await SeedDocumentAsync(context, d => d.Submit());
        WarehouseDocument second = await SeedDocumentAsync(context, d => d.Submit());
        var actor = Guid.NewGuid();
        RejectDocumentCommandHandler handler = CreateRejectHandler(context, actor, CreateRealIdempotencyService(context));
        var key = Guid.NewGuid();

        Result firstResult = await handler.Handle(
            new RejectDocumentCommand(first.Id, first.RowVersion, null, key), CancellationToken.None);
        Result secondResult = await handler.Handle(
            new RejectDocumentCommand(second.Id, second.RowVersion, null, key), CancellationToken.None);

        firstResult.IsSuccess.ShouldBeTrue();
        secondResult.IsFailure.ShouldBeTrue();
        secondResult.Error.ShouldBe(IdempotencyErrors.KeyReused);
        second.DocumentStatus.ShouldBe(DocumentStatus.Submitted);
    }

    [Fact]
    public async Task Reject_Should_NotCompleteRecord_OnFailedTransition_AndRetryReExecutes()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context); // Draft: reject is invalid
        var actor = Guid.NewGuid();
        RejectDocumentCommandHandler handler = CreateRejectHandler(context, actor, CreateRealIdempotencyService(context));
        var key = Guid.NewGuid();

        Result failed = await handler.Handle(
            new RejectDocumentCommand(document.Id, document.RowVersion, null, key), CancellationToken.None);

        failed.IsFailure.ShouldBeTrue();
        failed.Error.Code.ShouldBe("WarehouseDocuments.InvalidTransition");
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(0);

        document.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        Result retried = await handler.Handle(
            new RejectDocumentCommand(document.Id, document.RowVersion, null, key), CancellationToken.None);

        retried.IsSuccess.ShouldBeTrue();
        document.DocumentStatus.ShouldBe(DocumentStatus.Rejected);
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(1);
    }

    // ---- ReturnToDraft (real IdempotencyService) ----

    [Fact]
    public async Task ReturnToDraft_Should_ReplaySameKey_WithoutReExecutingTransition()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context, d =>
        {
            d.Submit();
            d.Reject();
        });
        var actor = Guid.NewGuid();
        ReturnDocumentToDraftCommandHandler handler = CreateReturnHandler(context, actor, CreateRealIdempotencyService(context));
        var command = new ReturnDocumentToDraftCommand(document.Id, document.RowVersion, null, Guid.NewGuid());

        Result first = await handler.Handle(command, CancellationToken.None);
        int rowVersionAfterFirst = document.RowVersion;
        Result second = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.ShouldBeTrue();
        second.IsSuccess.ShouldBeTrue();
        document.DocumentStatus.ShouldBe(DocumentStatus.Draft);
        document.RowVersion.ShouldBe(rowVersionAfterFirst);
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ReturnToDraft_Should_ReturnKeyReused_WhenSameKeyUsedForDifferentDocument()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument first = await SeedDocumentAsync(context, SeedRejected);
        WarehouseDocument second = await SeedDocumentAsync(context, SeedRejected);
        var actor = Guid.NewGuid();
        ReturnDocumentToDraftCommandHandler handler = CreateReturnHandler(context, actor, CreateRealIdempotencyService(context));
        var key = Guid.NewGuid();

        Result firstResult = await handler.Handle(
            new ReturnDocumentToDraftCommand(first.Id, first.RowVersion, null, key), CancellationToken.None);
        Result secondResult = await handler.Handle(
            new ReturnDocumentToDraftCommand(second.Id, second.RowVersion, null, key), CancellationToken.None);

        firstResult.IsSuccess.ShouldBeTrue();
        secondResult.IsFailure.ShouldBeTrue();
        secondResult.Error.ShouldBe(IdempotencyErrors.KeyReused);
        second.DocumentStatus.ShouldBe(DocumentStatus.Rejected);
    }

    // ---- Cancel (real IdempotencyService) ----

    [Fact]
    public async Task Cancel_Should_ReplaySameKey_WithoutReExecutingTransition()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        CancelDocumentCommandHandler handler = CreateCancelHandler(context, actor, CreateRealIdempotencyService(context));
        var command = new CancelDocumentCommand(document.Id, document.RowVersion, null, Guid.NewGuid());

        Result first = await handler.Handle(command, CancellationToken.None);
        int rowVersionAfterFirst = document.RowVersion;
        Result second = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.ShouldBeTrue();
        second.IsSuccess.ShouldBeTrue();
        document.DocumentStatus.ShouldBe(DocumentStatus.Cancelled);
        document.RowVersion.ShouldBe(rowVersionAfterFirst);
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Cancel_Should_ReturnKeyReused_WhenSameKeyUsedForDifferentDocument()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument first = await SeedDocumentAsync(context);
        WarehouseDocument second = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        CancelDocumentCommandHandler handler = CreateCancelHandler(context, actor, CreateRealIdempotencyService(context));
        var key = Guid.NewGuid();

        Result firstResult = await handler.Handle(
            new CancelDocumentCommand(first.Id, first.RowVersion, null, key), CancellationToken.None);
        Result secondResult = await handler.Handle(
            new CancelDocumentCommand(second.Id, second.RowVersion, null, key), CancellationToken.None);

        firstResult.IsSuccess.ShouldBeTrue();
        secondResult.IsFailure.ShouldBeTrue();
        secondResult.Error.ShouldBe(IdempotencyErrors.KeyReused);
        second.DocumentStatus.ShouldBe(DocumentStatus.Draft);
    }

    [Fact]
    public async Task Cancel_Should_RejectMissingKey_WhenRequiredModeEnabled()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        CancelDocumentCommandHandler handler = CreateCancelHandler(
            context, actor, CreateRealIdempotencyService(context), requireKey: true);

        Result result = await handler.Handle(
            new CancelDocumentCommand(document.Id, document.RowVersion, null, null), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("WarehouseDocuments.IdempotencyKeyRequired");
        document.DocumentStatus.ShouldBe(DocumentStatus.Draft);
        (await context.IdempotencyRecords.CountAsync()).ShouldBe(0);
    }

    // ---- Submit (substituted IdempotencyService; see class summary) ----

    [Fact]
    public async Task Submit_Should_ReplayStoredResponse_WithoutReExecutingSubmit()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        IIdempotencyService idempotency = Substitute.For<IIdempotencyService>();
        idempotency.TryBeginAsync<Guid>(Arg.Any<IdempotencyRequest>(), actor, Arg.Any<CancellationToken>())
            .Returns(new IdempotencyReplay<Guid>(true, document.Id));
        IDocumentPostingScopeResolver scopeResolver = Substitute.For<IDocumentPostingScopeResolver>();
        SubmitDocumentCommandHandler handler = CreateSubmitHandler(context, actor, idempotency, scopeResolver);

        Result result = await handler.Handle(
            new SubmitDocumentCommand(document.Id, document.RowVersion, Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        document.DocumentStatus.ShouldBe(DocumentStatus.Draft);
        await scopeResolver.DidNotReceive().ResolveAsync(
            Arg.Any<WarehouseDocument>(), Arg.Any<CancellationToken>());
        idempotency.DidNotReceive().Complete(
            Arg.Any<IdempotencyRequest>(), Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task Submit_Should_ReturnKeyReused_WhenServiceRejectsKeyAndPayloadMismatch()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        IIdempotencyService idempotency = Substitute.For<IIdempotencyService>();
        idempotency.TryBeginAsync<Guid>(Arg.Any<IdempotencyRequest>(), actor, Arg.Any<CancellationToken>())
            .Returns(Result.Failure<IdempotencyReplay<Guid>>(IdempotencyErrors.KeyReused));
        SubmitDocumentCommandHandler handler = CreateSubmitHandler(context, actor, idempotency, Substitute.For<IDocumentPostingScopeResolver>());

        Result result = await handler.Handle(
            new SubmitDocumentCommand(document.Id, document.RowVersion, Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(IdempotencyErrors.KeyReused);
        document.DocumentStatus.ShouldBe(DocumentStatus.Draft);
    }

    [Fact]
    public async Task Submit_Should_NotCompleteRecord_WhenRowVersionMismatches()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument document = await SeedDocumentAsync(context);
        var actor = Guid.NewGuid();
        IIdempotencyService idempotency = Substitute.For<IIdempotencyService>();
        idempotency.TryBeginAsync<Guid>(Arg.Any<IdempotencyRequest>(), actor, Arg.Any<CancellationToken>())
            .Returns(new IdempotencyReplay<Guid>(false, Guid.Empty));
        SubmitDocumentCommandHandler handler = CreateSubmitHandler(context, actor, idempotency, Substitute.For<IDocumentPostingScopeResolver>());

        Result result = await handler.Handle(
            new SubmitDocumentCommand(document.Id, document.RowVersion + 5, Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("WarehouseDocuments.RowVersionMismatch");
        idempotency.DidNotReceive().Complete(
            Arg.Any<IdempotencyRequest>(), Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    // ---- Helpers ----

    private static void SeedRejected(WarehouseDocument document)
    {
        document.Submit();
        document.Reject();
    }

    private static async Task<WarehouseDocument> SeedDocumentAsync(
        TestDbContext context, Action<WarehouseDocument>? transition = null)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), Guid.NewGuid(), DocumentType.Receiving, $"RCV-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        transition?.Invoke(document);
        context.WarehouseDocuments.Add(document);
        await context.SaveChangesAsync();
        return document;
    }

    private static IdempotencyService CreateRealIdempotencyService(TestDbContext context)
    {
        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(DateTime.UtcNow);
        return new IdempotencyService(context, CreateApplicationLock(), dateTimeProvider);
    }

    private static IUserContext CreateUserContext(Guid actor)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(actor);
        return userContext;
    }

    private static IScopeAuthorizationService CreateAuthorization()
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.CanAccessWarehouseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return authorization;
    }

    private static IOptions<WarehouseDocumentIdempotencyOptions> IdempotencyOptions(bool requireKey = false) =>
        Options.Create(new WarehouseDocumentIdempotencyOptions { RequireKey = requireKey });

    private static RejectDocumentCommandHandler CreateRejectHandler(
        TestDbContext context, Guid actor, IIdempotencyService idempotency, bool requireKey = false) =>
        new(context, CreateUserContext(actor), CreateAuthorization(), CreatePassthroughTransaction(),
            idempotency, IdempotencyOptions(requireKey));

    private static ReturnDocumentToDraftCommandHandler CreateReturnHandler(
        TestDbContext context, Guid actor, IIdempotencyService idempotency) =>
        new(context, CreateUserContext(actor), CreateAuthorization(), CreatePassthroughTransaction(),
            idempotency, IdempotencyOptions());

    private static CancelDocumentCommandHandler CreateCancelHandler(
        TestDbContext context, Guid actor, IIdempotencyService idempotency, bool requireKey = false) =>
        new(context, CreateUserContext(actor), CreateAuthorization(), CreatePassthroughTransaction(),
            idempotency, IdempotencyOptions(requireKey));

    private static SubmitDocumentCommandHandler CreateSubmitHandler(
        TestDbContext context, Guid actor, IIdempotencyService idempotency,
        IDocumentPostingScopeResolver scopeResolver)
    {
        IMaterialOperationLock materialLock = Substitute.For<IMaterialOperationLock>();
        materialLock.AcquireAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        ICapabilityCheckService capabilities = Substitute.For<ICapabilityCheckService>();
        capabilities.EnsureDomainCapabilitiesActiveAsync(
                Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        capabilities.EnsureAllowedAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        return new SubmitDocumentCommandHandler(
            context, CreateUserContext(actor), CreateAuthorization(), CreatePassthroughTransaction(),
            materialLock, CreateWarehouseOperationLock(), scopeResolver, capabilities,
            Options.Create(new AssetCreationOptions()), [], idempotency, IdempotencyOptions());
    }
}
