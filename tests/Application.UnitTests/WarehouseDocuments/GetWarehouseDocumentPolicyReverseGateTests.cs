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
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// G-1 at the policy layer (decision G-1, PRD §6.12): the <c>Reverse</c> action must be Disabled with
/// the Arabic remediation reason as soon as a posted Receiving has downstream consumption, so the UI
/// can stop the click instead of letting it fail at posting time. The paired positive case proves the
/// blocker is caused by the downstream movement and not by an unconditional refusal.
/// </summary>
public sealed class GetWarehouseDocumentPolicyReverseGateTests : BaseHandlerTest
{
    private const string BlockedCode = "WarehouseDocuments.ReceivingReversalBlockedByDownstream";

    private static readonly DateTime PostedAtUtc = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Handle_Should_DisableReverseWithArabicReason_WhenDownstreamMovementExists()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid documentId, _, _, _) = await SeedPostedReceivingAsync(context, withDownstreamMovement: true);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        DocumentActionAvailabilityResponse reverse = result.Value.Actions.Single(action => action.Action == "Reverse");
        reverse.Allowed.ShouldBeFalse();
        reverse.Presentation.ShouldBe("Disabled");
        reverse.ReasonCode.ShouldBe(BlockedCode);
        reverse.Reason.ShouldNotBeNullOrWhiteSpace();
        // The reason the wire carries is Arabic and points at the compensating Adjustment (تسوية).
        reverse.Reason!.ShouldContain("تسوية");
    }

    [Fact]
    public async Task Handle_Should_AllowReverse_WhenNoDownstreamMovementExists()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid documentId, _, _, _) = await SeedPostedReceivingAsync(context, withDownstreamMovement: false);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Actions.Single(action => action.Action == "Reverse").Allowed.ShouldBeTrue();
        result.Value.Blockers.ShouldNotContain(blocker => blocker.Code == BlockedCode);
    }

    [Fact]
    public async Task Handle_Should_DisableReverse_WhenSourceAssetHasCustodyReference()
    {
        // BE-INF-BUG-004a: the posting-time guard refuses reversal when a receipt-registered
        // asset has a dependent custody row, so the policy must surface the same blocker.
        await using TestDbContext context = CreateDbContext();
        (Guid documentId, Guid lineId, Guid materialId, Guid warehouseId) =
            await SeedPostedReceivingAsync(context, withDownstreamMovement: false);
        Asset asset = SeedSourceAsset(context, materialId, warehouseId, lineId);
        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, documentId, PostedAtUtc.AddHours(1)).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        DocumentActionAvailabilityResponse reverse = result.Value.Actions.Single(action => action.Action == "Reverse");
        reverse.Allowed.ShouldBeFalse();
        reverse.Presentation.ShouldBe("Disabled");
        reverse.ReasonCode.ShouldBe(BlockedCode);
        result.Value.Blockers.ShouldContain(blocker => blocker.Code == BlockedCode);
    }

    [Fact]
    public async Task Handle_Should_AllowReverse_WhenSourceAssetHasNoDependentReferences()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid documentId, Guid lineId, Guid materialId, Guid warehouseId) =
            await SeedPostedReceivingAsync(context, withDownstreamMovement: false);
        SeedSourceAsset(context, materialId, warehouseId, lineId);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Actions.Single(action => action.Action == "Reverse").Allowed.ShouldBeTrue();
        result.Value.Blockers.ShouldNotContain(blocker => blocker.Code == BlockedCode);
    }

    [Fact]
    public async Task Handle_Should_ExposeAttachmentUploadLimitsAndSignedOriginalMetadata()
    {
        await using TestDbContext context = CreateDbContext();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Receiving,
            $"RCV-{Guid.NewGuid():N}");
        context.WarehouseDocuments.Add(document);

        var attachmentId = Guid.NewGuid();
        var uploadedBy = Guid.NewGuid();
        var uploadedAtUtc = new DateTime(2026, 1, 2, 9, 30, 0, DateTimeKind.Utc);
        context.DocumentAttachments.Add(DocumentAttachment.Create(
            attachmentId,
            document.Id,
            AttachmentType.SignedOriginal,
            "policy-tests/original.pdf",
            "original.pdf",
            "application/pdf",
            2048,
            "checksum-1",
            uploadedBy,
            uploadedAtUtc));
        await context.SaveChangesAsync();
        document.SetSignedCopy(attachmentId).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(
            context,
            maxSizeBytes: 12345,
            allowedContentTypes: ["application/pdf"]);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(document.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.MaxSizeBytes.ShouldBe(12345);
        result.Value.AllowedContentTypes.ShouldBe(["application/pdf"]);
        result.Value.SignedOriginalSatisfied.ShouldBeTrue();
        result.Value.SatisfyingSignedOriginal.ShouldNotBeNull();
        SignedOriginalAttachmentResponse original = result.Value.SatisfyingSignedOriginal!;
        original.AttachmentId.ShouldBe(attachmentId);
        original.Filename.ShouldBe("original.pdf");
        original.MimeType.ShouldBe("application/pdf");
        original.Size.ShouldBe(2048);
        original.UploadedAtUtc.ShouldBe(uploadedAtUtc);
        original.UploadedBy.ShouldBe(uploadedBy);
        original.Checksum.ShouldBe("checksum-1");
    }

    private static Asset SeedSourceAsset(
        TestDbContext context, Guid materialId, Guid warehouseId, Guid lineId)
    {
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), materialId, warehouseId, lineId,
            $"AST-{Guid.NewGuid():N}", new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        context.SaveChanges();
        return asset;
    }

    private static async Task<(Guid DocumentId, Guid LineId, Guid MaterialId, Guid WarehouseId)> SeedPostedReceivingAsync(
        TestDbContext context, bool withDownstreamMovement)
    {
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            warehouseId,
            DocumentType.Receiving,
            $"RCV-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        document.MarkPosted(Guid.NewGuid(), PostedAtUtc).IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);

        Result<DocumentLine> line = DocumentLine.Create(
            lineId,
            document.Id,
            materialId,
            DocumentLineType.Normal,
            4m,
            Guid.NewGuid(),
            4m,
            null,
            null,
            null);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);
        await context.SaveChangesAsync();

        if (withDownstreamMovement)
        {
            Result<StockMovement> movement = StockMovement.Create(
                Guid.NewGuid(),
                warehouseId,
                materialId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                MovementType.Issue,
                -1m,
                Guid.NewGuid(),
                PostedAtUtc.AddHours(1));
            movement.IsSuccess.ShouldBeTrue();
            context.StockMovements.Add(movement.Value);
            await context.SaveChangesAsync();
        }

        return (document.Id, lineId, materialId, warehouseId);
    }

    private static GetWarehouseDocumentPolicyQueryHandler CreateHandler(
        TestDbContext context,
        long maxSizeBytes = 20 * 1024 * 1024,
        string[]? allowedContentTypes = null)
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

        var attachmentStorageOptions = new AttachmentStorageOptions
        {
            MaxFileSizeInBytes = maxSizeBytes,
            AllowedMimeTypes = allowedContentTypes ?? ["application/pdf"]
        };

        var handler = new GetWarehouseDocumentPolicyQueryHandler(
            context,
            userContext,
            scopeAuthorization,
            Substitute.For<IDocumentPostingScopeResolver>(),
            Substitute.For<IInventoryFreezePolicyService>(),
            Substitute.For<ICapabilityCheckService>(),
            [],
            Options.Create(new AssetCreationOptions()),
            Options.Create(attachmentStorageOptions),
            dateTimeProvider,
            Options.Create(new WarehouseCapabilityMigrationOptions()));

        return handler;
    }
}
