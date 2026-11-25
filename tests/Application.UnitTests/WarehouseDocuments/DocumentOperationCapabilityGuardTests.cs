using Application.Abstractions.Warehouses;
using Application.WarehouseDocuments;
using Application.Warehouses;
using Domain.Common;
using Domain.WarehouseDocuments;
using Microsoft.Extensions.Options;
using NSubstitute;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

public sealed class DocumentOperationCapabilityGuardTests
{
    [Theory]
    [InlineData(DocumentType.Receiving, OperationType.Receiving)]
    [InlineData(DocumentType.Issue, OperationType.Issue)]
    [InlineData(DocumentType.Transfer, OperationType.Transfer)]
    [InlineData(DocumentType.Return, OperationType.Return)]
    [InlineData(DocumentType.Adjustment, OperationType.Adjustment)]
    [InlineData(DocumentType.Opening, OperationType.Opening)]
    public async Task EnsureLineOperationAsync_ShouldMapEveryDocumentTypeToItsOperation(
        DocumentType documentType,
        OperationType operationType)
    {
        ICapabilityCheckService capabilities = Substitute.For<ICapabilityCheckService>();
        capabilities.EnsureDomainCapabilitiesActiveAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        capabilities.EnsureAllowedAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), documentType, "TEST-1");
        var domainId = Guid.NewGuid();

        Result result = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, domainId, capabilities,
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = true }),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await capabilities.Received(1).EnsureDomainCapabilitiesActiveAsync(
            document.WarehouseId, Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { domainId })), Arg.Any<CancellationToken>());
        await capabilities.Received(1).EnsureAllowedAsync(
            document.WarehouseId, Arg.Any<Guid>(), operationType, Arg.Any<CancellationToken>());
        await capabilities.DidNotReceive().EnsureAllowedAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Is<OperationType>(operation => operation != operationType), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnsureLineOperationAsync_ShouldRequireActiveDomainCapabilityButSkipOperationInCompatibilityMode()
    {
        ICapabilityCheckService capabilities = Substitute.For<ICapabilityCheckService>();
        capabilities.EnsureDomainCapabilitiesActiveAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), DocumentType.Transfer, "TEST-2");

        Result result = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, Guid.NewGuid(), capabilities,
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = false }),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await capabilities.Received(1).EnsureDomainCapabilitiesActiveAsync(
            document.WarehouseId, Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
        await capabilities.DidNotReceive().EnsureAllowedAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnsureLineOperationAsync_ShouldRejectInactiveDomainCapabilityEvenInCompatibilityMode()
    {
        ICapabilityCheckService capabilities = Substitute.For<ICapabilityCheckService>();
        capabilities.EnsureDomainCapabilitiesActiveAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Failure(Error.Problem("Test.CapabilityInactive", "Domain capability inactive."))));
        var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), DocumentType.Receiving, "TEST-3");

        Result result = await DocumentOperationCapabilityGuard.EnsureLineOperationAsync(
            document, Guid.NewGuid(), capabilities,
            Options.Create(new WarehouseCapabilityMigrationOptions { UseOperationCapabilities = false }),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Test.CapabilityInactive");
        await capabilities.DidNotReceive().EnsureAllowedAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>());
    }
}
