using Application.InventoryBalances.Reconciliation;

namespace Application.UnitTests.InventoryBalances.Reconciliation;

public sealed class InventoryBalanceReconciliationRequestTests
{
    private static readonly Guid WarehouseA = Guid.NewGuid();
    private static readonly Guid WarehouseB = Guid.NewGuid();

    [Fact]
    public void NormalizeAndValidate_ShouldCollapseDuplicatesInFirstSeenOrder()
    {
        var request = new InventoryBalanceReconciliationRequest(
            [WarehouseA, WarehouseB, WarehouseA, WarehouseB]);

        IReadOnlyList<Guid> normalized = request.NormalizeAndValidate();

        normalized.ShouldBe(new[] { WarehouseA, WarehouseB });
    }

    [Fact]
    public void NormalizeAndValidate_ShouldAcceptBoundaryPaging()
    {
        var request = new InventoryBalanceReconciliationRequest(
            [WarehouseA], Page: 1, PageSize: InventoryBalanceReconciliationRequest.MaxPageSize);

        IReadOnlyList<Guid> normalized = request.NormalizeAndValidate();

        normalized.ShouldBe(new[] { WarehouseA });
    }

    [Fact]
    public void NormalizeAndValidate_ShouldRefuseAnEmptyWarehouseScope()
    {
        var request = new InventoryBalanceReconciliationRequest([]);

        Should.Throw<ArgumentException>(() => request.NormalizeAndValidate());
    }

    [Fact]
    public void NormalizeAndValidate_ShouldRefuseNullWarehouseScope()
    {
        var request = new InventoryBalanceReconciliationRequest(null!);

        Should.Throw<ArgumentNullException>(() => request.NormalizeAndValidate());
    }

    [Fact]
    public void NormalizeAndValidate_ShouldRefuseEmptyWarehouseId()
    {
        var request = new InventoryBalanceReconciliationRequest([WarehouseA, Guid.Empty]);

        Should.Throw<ArgumentException>(() => request.NormalizeAndValidate());
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-1, 100)]
    [InlineData(1, 0)]
    [InlineData(1, -5)]
    [InlineData(1, InventoryBalanceReconciliationRequest.MaxPageSize + 1)]
    public void NormalizeAndValidate_ShouldRefuseOutOfRangePaging(int page, int pageSize)
    {
        var request = new InventoryBalanceReconciliationRequest([WarehouseA], page, pageSize);

        Should.Throw<ArgumentOutOfRangeException>(() => request.NormalizeAndValidate());
    }

    [Theory]
    [InlineData("Drifted", InventoryBalanceMismatchKind.Drifted)]
    [InlineData("MissingCacheRow", InventoryBalanceMismatchKind.MissingCacheRow)]
    [InlineData("OrphanCacheRow", InventoryBalanceMismatchKind.OrphanCacheRow)]
    [InlineData("NegativeLedgerSum", InventoryBalanceMismatchKind.NegativeLedgerSum)]
    public void FromDatabaseCode_ShouldMapEveryMismatchCode(string code, InventoryBalanceMismatchKind expected)
    {
        InventoryBalanceMismatchKinds.FromDatabaseCode(code).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Matched")]
    [InlineData("drifted")]
    [InlineData("")]
    [InlineData("SomethingElse")]
    public void FromDatabaseCode_ShouldRefuseMatchedAndUnknownCodes(string code)
    {
        Should.Throw<ArgumentOutOfRangeException>(
            () => InventoryBalanceMismatchKinds.FromDatabaseCode(code));
    }
}
