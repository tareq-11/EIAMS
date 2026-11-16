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
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// F-16: the Revise policy action must be gated on <c>document.revise</c>, not <c>document.update</c>.
/// The two tests pin the fix from both sides so a regression to the old permission cannot pass.
/// </summary>
public sealed class GetWarehouseDocumentPolicyReviseGatingTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_Should_NotAllowRevise_WhenOnlyUpdatePermissionIsGranted()
    {
        await using TestDbContext context = CreateDbContext();
        Guid documentId = await SeedRejectedDocumentAsync(context);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context, update: true, revise: false);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Actions.Single(action => action.Action == "Revise").Allowed.ShouldBeFalse();
    }

    [Fact]
    public async Task Handle_Should_AllowRevise_WhenRevisePermissionIsGranted()
    {
        await using TestDbContext context = CreateDbContext();
        Guid documentId = await SeedRejectedDocumentAsync(context);
        GetWarehouseDocumentPolicyQueryHandler handler = CreateHandler(context, update: false, revise: true);

        Result<WarehouseDocumentPolicyResponse> result =
            await handler.Handle(new GetWarehouseDocumentPolicyQuery(documentId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Actions.Single(action => action.Action == "Revise").Allowed.ShouldBeTrue();
    }

    private static async Task<Guid> SeedRejectedDocumentAsync(TestDbContext context)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Receiving,
            $"RCV-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        document.Reject().IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);
        await context.SaveChangesAsync();

        return document.Id;
    }

    private static GetWarehouseDocumentPolicyQueryHandler CreateHandler(
        TestDbContext context,
        bool update,
        bool revise)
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
                PermissionCodes.WarehouseDocuments.Edit => update,
                PermissionCodes.WarehouseDocuments.Revise => revise,
                _ => false
            });

        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        dateTimeProvider.UtcNow.Returns(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var handler = new GetWarehouseDocumentPolicyQueryHandler(
            context,
            userContext,
            scopeAuthorization,
            Substitute.For<IDocumentPostingScopeResolver>(),
            Substitute.For<IInventoryFreezePolicyService>(),
            Substitute.For<ICapabilityCheckService>(),
            [],
            Options.Create(new AssetCreationOptions()),
            Options.Create(new AttachmentStorageOptions()),
            dateTimeProvider,
            Options.Create(new WarehouseCapabilityMigrationOptions()));

        return handler;
    }
}
