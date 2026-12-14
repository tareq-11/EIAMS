using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.Repair;
using Shouldly;

namespace Application.UnitTests.InventoryBalances.Repair;

public sealed class InventoryBalanceRepairRequestTests
{
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly Guid MaterialId = Guid.NewGuid();

    [Fact]
    public void NormalizeAndValidate_TrimsReasonAndAcceptsConfirmedSingleWarehouseMismatch()
    {
        InventoryBalanceRepairRequest request = ValidRequest() with { Reason = "  correction  " };

        request.NormalizeAndValidate(out string? failure).ShouldBe("correction");
        failure.ShouldBeNull();
    }

    [Theory]
    [InlineData(false, "reason")]
    [InlineData(true, "   ")]
    [InlineData(true, "")]
    public void NormalizeAndValidate_RejectsMissingConfirmationOrReason(bool confirmed, string? reason)
    {
        InventoryBalanceRepairRequest request = ValidRequest() with
        {
            Confirmed = confirmed,
            Reason = reason
        };

        request.NormalizeAndValidate(out string? failure).ShouldBeNull();
        failure.ShouldNotBeNull();
    }

    [Fact]
    public void NormalizeAndValidate_RejectsReasonLongerThan500AfterTrimming()
    {
        InventoryBalanceRepairRequest request = ValidRequest() with { Reason = new string('x', 501) };

        request.NormalizeAndValidate(out string? failure).ShouldBeNull();
        failure!.ShouldContain("500");
    }

    [Fact]
    public void NormalizeAndValidate_RejectsDuplicateKeysAndMoreThan200Items()
    {
        InventoryBalanceRepairItem item = ValidItem();
        InventoryBalanceRepairRequest duplicate = ValidRequest() with { Items = [item, item] };
        InventoryBalanceRepairRequest tooMany = ValidRequest() with
        {
            Items = Enumerable.Range(0, 201)
                .Select(index => ValidItem() with { MaterialId = GuidFromInt(index + 1) })
                .ToArray()
        };

        duplicate.NormalizeAndValidate(out string? duplicateFailure).ShouldBeNull();
        duplicateFailure!.ShouldContain("unique");
        tooMany.NormalizeAndValidate(out string? countFailure).ShouldBeNull();
        countFailure!.ShouldContain("200");
    }

    [Fact]
    public void NormalizeAndValidate_RejectsMultipleWarehousesAndUnknownClassification()
    {
        InventoryBalanceRepairRequest multipleWarehouses = ValidRequest() with
        {
            Items = [ValidItem(), ValidItem() with { MaterialId = Guid.NewGuid(), WarehouseId = Guid.NewGuid() }]
        };
        InventoryBalanceRepairRequest negative = ValidRequest() with
        {
            Items = [ValidItem() with { Kind = (InventoryBalanceMismatchKind)999 }]
        };

        multipleWarehouses.NormalizeAndValidate(out string? scopeFailure).ShouldBeNull();
        scopeFailure!.ShouldContain("one warehouse");
        negative.NormalizeAndValidate(out string? negativeFailure).ShouldBeNull();
        negativeFailure!.ShouldContain("invalid");
    }

    private static InventoryBalanceRepairRequest ValidRequest() =>
        new(ActorId, [ValidItem()], "repair", true);

    private static InventoryBalanceRepairItem ValidItem() =>
        new(WarehouseId, MaterialId, InventoryBalanceMismatchKind.Drifted, 4m, 2, 5m);

    private static Guid GuidFromInt(int value)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, value);
        return new Guid(bytes);
    }
}
