using Infrastructure.Ledger.Reconciliation;

namespace Application.UnitTests.InventoryBalances.Reconciliation;

public sealed class InventoryBalanceVerificationOptionsTests
{
    [Fact]
    public void Defaults_ShouldBeDailyWithSafeStartupDelayAndBoundedWork()
    {
        var options = new InventoryBalanceVerificationOptions();

        options.Enabled.ShouldBeTrue();
        options.Interval.ShouldBe(TimeSpan.FromDays(1));
        options.InitialDelay.ShouldBeGreaterThan(TimeSpan.Zero);
        options.MaximumLoggedFindingsPerCycle.ShouldBeInRange(1, 10_000);
        options.WarehouseBatchSize.ShouldBeInRange(1, 500);
    }

    [Fact]
    public void Defaults_ShouldUseAnAdvisoryLockKeyDistinctFromExistingWorkers()
    {
        var options = new InventoryBalanceVerificationOptions();

        // 90421001 = polymorphic reference audit, 90421002 = file cleanup.
        options.AdvisoryLockKey.ShouldNotBe(0);
        options.AdvisoryLockKey.ShouldNotBe(90_421_001);
        options.AdvisoryLockKey.ShouldNotBe(90_421_002);
        options.AdvisoryLockKey.ShouldBe(90_421_003);
    }

    [Fact]
    public void SectionName_ShouldMatchTheBoundConfigurationSection()
    {
        InventoryBalanceVerificationOptions.SectionName.ShouldBe("InventoryBalanceVerification");
    }
}
