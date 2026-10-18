using Application.Abstractions.Policy;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// Focused coverage for the F-08 fix: policy blockers are labelled with the fully-qualified error
/// code the domain emits (<c>WarehouseDocuments.PaperReferenceRequired</c>), while the catalogue is
/// keyed by the bare UPPER_SNAKE code (<c>PAPER_REFERENCE_REQUIRED</c>), so <see cref="PolicyReasonAr.For"/>
/// must resolve both forms to the same Arabic text and never fall back to English.
/// </summary>
public sealed class PolicyReasonArResolutionTests
{
    [Theory]
    [InlineData("WarehouseDocuments.PaperReferenceRequired", "PAPER_REFERENCE_REQUIRED")]
    [InlineData("WarehouseDocuments.SignedCopyRequired", "SIGNED_COPY_REQUIRED")]
    [InlineData("WarehouseDocuments.PostScopeDenied", "POST_SCOPE_DENIED")]
    [InlineData("WarehouseDocuments.ReverseScopeDenied", "REVERSE_SCOPE_DENIED")]
    [InlineData("Warehouses.NotFound", "NOT_FOUND")]
    [InlineData("Warehouses.Inactive", "INACTIVE")]
    [InlineData("Warehouses.CannotHoldStock", "CANNOT_HOLD_STOCK")]
    [InlineData("InventoryBalances.InsufficientQuantity", "INSUFFICIENT_QUANTITY")]
    [InlineData("InventoryCounts.PostingBlocked", "POSTING_BLOCKED")]
    [InlineData("WarehouseCapabilityOperations.OperationNotGranted", "OPERATION_NOT_GRANTED")]
    [InlineData("WarehouseCapabilityOperations.CapabilityInactive", "CAPABILITY_INACTIVE")]
    [InlineData(
        "WarehouseDocuments.ReceivingReversalBlockedByDownstream",
        "RECEIVING_REVERSAL_BLOCKED_BY_DOWNSTREAM")]
    public void For_ResolvesDottedCodesToTheirBareCatalogueEntry(string dotted, string bare)
    {
        string arabic = PolicyReasonAr.For(dotted);

        arabic.ShouldNotBeNullOrWhiteSpace();
        arabic.ShouldNotBe(PolicyReasonAr.Unmapped);
        arabic.ShouldBe(PolicyReasonAr.For(bare));
        arabic.Any(char.IsAsciiLetter).ShouldBeFalse();
    }

    [Fact]
    public void For_StillReturnsUnmappedForADottedCodeWithNoCatalogueEntry()
    {
        PolicyReasonAr.For("WarehouseDocuments.SomeCodeNobodyMapped").ShouldBe(PolicyReasonAr.Unmapped);
    }
}
