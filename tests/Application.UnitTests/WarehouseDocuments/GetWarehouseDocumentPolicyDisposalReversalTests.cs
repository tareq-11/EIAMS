using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.InventoryCounts;
using Application.Abstractions.Posting;
using Application.Abstractions.Storage;
using Application.Abstractions.Warehouses;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.GetPolicy;
using Application.Warehouses;
using Domain.Common;
using Domain.InventoryAdjustments;
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// D-ADJ-01: a disposal (Adjustment kind Disposal) is terminal and can never be reversed, so the
/// posted document's policy must disable Reverse with the governed Arabic sentence for
/// <c>Disposals.ReversalNotAllowed</c> — the same refusal <c>AdjustmentReversalSideEffectStrategy</c>
/// produces when the command path is invoked anyway. This is the behavioural counterpart of the
/// catalogue-coverage scan: code <c>Disposals.ReversalNotAllowed</c> once rode the wire without a
/// <c>PolicyReasonAr</c> entry, so the user read the generic "reason unavailable" placeholder.
/// </summary>
public sealed class GetWarehouseDocumentPolicyDisposalReversalTests : BaseHandlerTest
{
    private const string BlockedCode = "Disposals.ReversalNotAllowed";
    private const string BlockedArabic = "سند الإعدام نهائي ولا يمكن عكسه.";

    [Fact]
    public async Task Handle_Should_DisableReverseWithGovernedArabic_WhenPostedDisposal()
    {
        await using TestDbContext context = CreateDbContext();
        Guid documentId = await SeedPostedAdjustmentAsync(context, AdjustmentKind.Disposal);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        DocumentActionAvailabilityResponse reverse = result.Value.Actions.Single(action => action.Action == "Reverse");
        reverse.Allowed.ShouldBeFalse();
        reverse.Presentation.ShouldBe("Disabled");
        reverse.ReasonCode.ShouldBe(BlockedCode);
        // The wire sentence is the governed catalogue entry, not PolicyReasonAr.Unmapped.
        reverse.Reason.ShouldBe(BlockedArabic);

        DocumentPolicyBlockerResponse blocker = result.Value.Blockers.Single(item => item.Action == "Reverse");
        blocker.Code.ShouldBe(BlockedCode);
        blocker.Message.ShouldBe(BlockedArabic);
    }

    [Fact]
    public async Task Handle_Should_NotBlockReverse_WhenPostedAdjustmentIsNotADisposal()
    {
        await using TestDbContext context = CreateDbContext();
        Guid documentId = await SeedPostedAdjustmentAsync(context, AdjustmentKind.DirectCorrection);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Actions.Single(action => action.Action == "Reverse").Allowed.ShouldBeTrue();
        result.Value.Blockers.ShouldNotContain(blocker => blocker.Action == "Reverse");
    }

    private static async Task<Guid> SeedPostedAdjustmentAsync(TestDbContext context, AdjustmentKind kind)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Adjustment,
            $"ADJ-{Guid.NewGuid():N}");
        // ValidateForPosting requires a signed copy even for the Draft → Posted adjustment path.
        document.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        document.MarkPosted(Guid.NewGuid(), new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc))
            .IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);

        Result<InventoryAdjustment> adjustment = InventoryAdjustment.Create(
            document.Id,
            null,
            kind,
            "سبب التسوية");
        adjustment.IsSuccess.ShouldBeTrue();
        adjustment.Value.MarkPosted().IsSuccess.ShouldBeTrue();
        context.InventoryAdjustments.Add(adjustment.Value);
        await context.SaveChangesAsync();

        return document.Id;
    }

    private static GetWarehouseDocumentPolicyQueryHandler CreateHandler(TestDbContext context)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());

        IScopeAuthorizationService scopeAuthorization = Substitute.For<IScopeAuthorizationService>();
        scopeAuthorization
            .HasPermissionAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => callInfo.ArgAt<string>(1) == PermissionCodes.WarehouseDocuments.View);
        scopeAuthorization
            .CanAccessWarehouseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        scopeAuthorization
            .HasPermissionInScopeAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<ScopeType>(),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => callInfo.ArgAt<string>(1) switch
            {
                PermissionCodes.WarehouseDocuments.View => true,
                PermissionCodes.WarehouseDocuments.Reverse => true,
                _ => false
            });

        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        return new GetWarehouseDocumentPolicyQueryHandler(
            context,
            userContext,
            scopeAuthorization,
            Substitute.For<IDocumentPostingScopeResolver>(),
            Substitute.For<IInventoryFreezePolicyService>(),
            Substitute.For<ICapabilityCheckService>(),
            [],
            Options.Create(new AssetCreationOptions()),
            Options.Create(new AttachmentStorageOptions
            {
                MaxFileSizeInBytes = 20 * 1024 * 1024,
                AllowedMimeTypes = ["application/pdf"]
            }),
            dateTimeProvider,
            Options.Create(new WarehouseCapabilityMigrationOptions()));
    }
}
