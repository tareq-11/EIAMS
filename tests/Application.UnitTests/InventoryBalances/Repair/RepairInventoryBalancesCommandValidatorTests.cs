using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.RepairBalances;
using FluentValidation.Results;

namespace Application.UnitTests.InventoryBalances.Repair;

public sealed class RepairInventoryBalancesCommandValidatorTests
{
    private readonly RepairInventoryBalancesCommandValidator validator = new();

    [Fact]
    public async Task ValidRequest_IsAccepted()
    {
        ValidationResult result = await validator.ValidateAsync(ValidCommand());

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("   ", true)]
    [InlineData("reason", false)]
    public async Task MissingReasonOrConfirmation_IsRejected(string? reason, bool confirmed)
    {
        ValidationResult result = await validator.ValidateAsync(ValidCommand() with { Reason = reason, Confirmed = confirmed });

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public async Task OverlongTrimmedReason_IsRejected()
    {
        ValidationResult result = await validator.ValidateAsync(ValidCommand() with { Reason = new string('r', 501) });

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public async Task DuplicateKeysAndMultipleWarehouses_AreRejected()
    {
        RepairInventoryBalanceItem item = ValidItem();
        RepairInventoryBalancesCommand duplicate = ValidCommand() with { Items = [item, item] };
        RepairInventoryBalancesCommand multipleWarehouses = ValidCommand() with
        {
            Items =
            [
                item,
                ValidItem() with { WarehouseId = Guid.NewGuid(), MaterialId = Guid.NewGuid() }
            ]
        };

        (await validator.ValidateAsync(duplicate)).IsValid.ShouldBeFalse();
        (await validator.ValidateAsync(multipleWarehouses)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public async Task EmptyAndOversizedBatches_AreRejected()
    {
        RepairInventoryBalancesCommand empty = ValidCommand() with { Items = [] };
        RepairInventoryBalancesCommand oversized = ValidCommand() with
        {
            Items = Enumerable.Range(0, 201)
                .Select(index => ValidItem() with { MaterialId = GuidFromInt(index + 1) })
                .ToArray()
        };

        (await validator.ValidateAsync(empty)).IsValid.ShouldBeFalse();
        (await validator.ValidateAsync(oversized)).IsValid.ShouldBeFalse();
    }

    private static RepairInventoryBalancesCommand ValidCommand() =>
        new([ValidItem()], "متابعة فرق موثق", true);

    private static RepairInventoryBalanceItem ValidItem() =>
        new(Guid.NewGuid(), Guid.NewGuid(), InventoryBalanceMismatchKind.Drifted, 4m, 1, 5m);

    private static Guid GuidFromInt(int value)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, value);
        return new Guid(bytes);
    }
}
