using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Idempotency;
using Application.Abstractions.Policy;
using Application.Abstractions.Posting;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.Post;
using Domain.Common;
using Domain.WarehouseDocuments;
using NSubstitute;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// D-AR-01: the warning a posting returns must carry the Arabic sentence the producing service
/// authored, not a fresh lookup of its code. <see cref="PolicyReasonAr"/> is keyed by the codes the
/// document policy emits, and the freeze codes (<c>InventoryCounts.SoftFreezeActive</c>) are not in
/// its catalogue, so re-deriving the text in the command handler degrades every freeze warning to
/// the generic <see cref="PolicyReasonAr.Unmapped"/> sentence - which is what shipped before this
/// test.
/// </summary>
public sealed class PostDocumentFreezeWarningLocalizationTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_Should_PassTheServiceAuthoredArabicWarningMessageThrough()
    {
        await using TestDbContext context = CreateDbContext();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Receiving,
            $"RCV-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);
        await context.SaveChangesAsync();

        var countId = Guid.NewGuid();
        const string WarningMessage =
            "تم متابعة الترحيل رغم وجود جرد ساري بسياسة تجميد مرن في هذا المستودع.";
        IDocumentPostingCoordinator coordinator = Substitute.For<IDocumentPostingCoordinator>();
        coordinator
            .PostAsync(
                Arg.Any<Guid>(),
                Arg.Any<int>(),
                Arg.Any<Guid>(),
                Arg.Any<IdempotencyRequest>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(new PostingOutcome(
                document.Id,
                [new PostingWarning("InventoryCounts.SoftFreezeActive", WarningMessage, countId, document.WarehouseId)])));

        PostDocumentCommandHandler handler = CreateHandler(context, document, coordinator);

        Result<PostDocumentResponse> result = await handler.Handle(
            new PostDocumentCommand(document.Id, document.RowVersion),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        PostDocumentWarningResponse warning = result.Value.Warnings.Single();
        warning.Code.ShouldBe("InventoryCounts.SoftFreezeActive");
        warning.Message.ShouldBe(WarningMessage);
        warning.Message.ShouldNotBe(PolicyReasonAr.Unmapped);
        warning.CountId.ShouldBe(countId);
        warning.WarehouseId.ShouldBe(document.WarehouseId);
    }

    private static PostDocumentCommandHandler CreateHandler(
        TestDbContext context,
        WarehouseDocument document,
        IDocumentPostingCoordinator coordinator)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());

        IScopeAuthorizationService scopeAuthorization = Substitute.For<IScopeAuthorizationService>();
        scopeAuthorization.HasPermissionAsync(
                Arg.Any<Guid>(), PermissionCodes.WarehouseDocuments.Post, Arg.Any<CancellationToken>())
            .Returns(true);
        scopeAuthorization.CanAccessWarehouseAsync(
                Arg.Any<Guid>(), document.WarehouseId, Arg.Any<CancellationToken>())
            .Returns(true);
        scopeAuthorization
            .HasPermissionInScopeAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<ScopeType>(),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);

        IDocumentPostingScopeResolver scopeResolver = Substitute.For<IDocumentPostingScopeResolver>();
        scopeResolver
            .ResolveAsync(Arg.Any<WarehouseDocument>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyCollection<Guid>>([document.WarehouseId]));

        return new PostDocumentCommandHandler(
            context,
            userContext,
            scopeAuthorization,
            scopeResolver,
            coordinator);
    }
}
