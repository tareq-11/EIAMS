using Application.InventoryCounts.Plan;
using Application.InventoryCounts.RecordActualBatch;
using Domain.Common;
using Domain.InventoryCounts;
using FluentValidation.TestHelper;

namespace Application.UnitTests.M7;

public sealed class InventoryCountValidatorsTests
{
    [Fact]
    public void PlanValidator_Should_AcceptEachValidScopeShape()
    {
        // Arrange
        var validator = new PlanInventoryCountCommandValidator();
        var warehouseId = Guid.NewGuid();
        var selectedMaterialId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        PlanInventoryCountCommand[] commands =
        [
            new(warehouseId, InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse,
                null, [], FreezePolicy.SoftFreeze),
            new(warehouseId, InventoryCountType.Cycle, InventoryCountScopeType.MaterialDomain,
                domainId, [], FreezePolicy.SoftFreeze),
            new(warehouseId, InventoryCountType.Surprise, InventoryCountScopeType.SelectedMaterials,
                null, [selectedMaterialId], FreezePolicy.SoftFreeze)
        ];

        // Act
        TestValidationResult<PlanInventoryCountCommand>[] results = commands
            .Select(command => validator.TestValidate(command))
            .ToArray();

        // Assert
        results.ShouldAllBe(result => result.IsValid);
    }

    [Theory]
    [InlineData(FreezePolicy.HardFreeze, "Stock is quarantined for recall")]
    [InlineData(FreezePolicy.NoFreeze, "Quarter-end reconciliation window")]
    public void PlanValidator_Should_AcceptHardAndNoFreeze_WithRequiredReason(
        FreezePolicy freezePolicy,
        string reason)
    {
        // Decision (a): all three freeze policies are plannable now.
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Cycle,
            InventoryCountScopeType.EntireWarehouse,
            null,
            [],
            freezePolicy,
            reason);

        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(item => item.FreezePolicy);
        result.ShouldNotHaveValidationErrorFor(item => item.FreezePolicyReason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PlanValidator_Should_RequireNonBlankReason_ForNonSoftFreeze(string? reason)
    {
        // Decision (f): HardFreeze/NoFreeze require a non-blank reason pinned to the count row.
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Cycle,
            InventoryCountScopeType.EntireWarehouse,
            null,
            [],
            FreezePolicy.HardFreeze,
            reason);

        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.FreezePolicyReason)
            .WithErrorCode(InventoryCountErrors.FreezePolicyReasonRequired.Code);
        result.Errors.Single(error => error.PropertyName == nameof(PlanInventoryCountCommand.FreezePolicyReason))
            .ErrorMessage.ShouldBe(InventoryCountErrors.FreezePolicyReasonRequired.Description);
    }

    [Fact]
    public void PlanValidator_Should_RejectNonSoftFreeze_WhenReasonExceeds500Characters()
    {
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Cycle,
            InventoryCountScopeType.EntireWarehouse,
            null,
            [],
            FreezePolicy.NoFreeze,
            new string('م', 501));

        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.FreezePolicyReason)
            .WithErrorCode(InventoryCountErrors.ReasonTooLong.Code);
    }

    [Fact]
    public void PlanValidator_Should_RejectReason_CarriedBySoftFreeze()
    {
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Surprise,
            InventoryCountScopeType.EntireWarehouse,
            null,
            [],
            FreezePolicy.SoftFreeze,
            "Must not carry a reason");

        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.FreezePolicyReason)
            .WithErrorCode(InventoryCountErrors.FreezePolicyReasonNotAllowed.Code);
    }

    [Fact]
    public void PlanValidator_Should_AcceptSoftFreeze()
    {
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Surprise,
            InventoryCountScopeType.EntireWarehouse,
            null,
            [],
            FreezePolicy.SoftFreeze);

        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(item => item.FreezePolicy);
        result.ShouldNotHaveValidationErrorFor(item => item.FreezePolicyReason);
    }

    [Fact]
    public void PlanValidator_Should_RejectFieldsThatDoNotMatchScope()
    {
        // Arrange
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(),
            InventoryCountType.Cycle,
            InventoryCountScopeType.EntireWarehouse,
            Guid.NewGuid(),
            [Guid.NewGuid()],
            FreezePolicy.NoFreeze);

        // Act
        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(item => item.MaterialDomainId);
        result.ShouldHaveValidationErrorFor(item => item.MaterialIds);
    }

    [Fact]
    public void PlanValidator_Should_RejectEmptySelectedMaterials()
    {
        // Arrange
        var validator = new PlanInventoryCountCommandValidator();
        var command = new PlanInventoryCountCommand(
            Guid.NewGuid(), InventoryCountType.Cycle, InventoryCountScopeType.SelectedMaterials,
            null, [], FreezePolicy.NoFreeze);

        // Act
        TestValidationResult<PlanInventoryCountCommand> result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(item => item.MaterialIds);
    }

    [Fact]
    public void ActualsValidator_Should_RejectDuplicateAndOversizedBatches()
    {
        // Arrange
        var validator = new RecordInventoryCountActualsCommandValidator();
        var lineId = Guid.NewGuid();
        InventoryCountActualInput[] actuals = Enumerable.Range(0, 101)
            .Select(index => new InventoryCountActualInput(index < 2 ? lineId : Guid.NewGuid(), 1m))
            .ToArray();
        var command = new RecordInventoryCountActualsCommand(Guid.NewGuid(), actuals, 1);

        // Act
        TestValidationResult<RecordInventoryCountActualsCommand> result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(item => item.Actuals);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1.0001)]
    public void ActualsValidator_Should_RejectInvalidQuantity(decimal quantity)
    {
        // Arrange
        var validator = new RecordInventoryCountActualsCommandValidator();
        var command = new RecordInventoryCountActualsCommand(
            Guid.NewGuid(), [new InventoryCountActualInput(Guid.NewGuid(), quantity)], 1);

        // Act
        TestValidationResult<RecordInventoryCountActualsCommand> result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor("Actuals[0].ActualQuantity");
    }
}
