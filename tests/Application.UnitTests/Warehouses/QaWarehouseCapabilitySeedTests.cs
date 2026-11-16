using System.Text.RegularExpressions;
using Domain.Common;

namespace Application.UnitTests.Warehouses;

/// <summary>
/// The Opening capability is a grant of its own, separate from Receiving
/// (OperationType.Opening), so a QA database that never granted it cannot post its first Opening
/// document: the API answers 400 OPENING_DOCUMENTS_OPENING_CAPABILITY_NOT_GRANTED and the
/// journey needs a manual configuration write. The QA seed
/// (scripts/qa-seed-warehouse-capabilities.sql) is what produces that state without the manual
/// step, so its contract is asserted here.
///
/// The seed is SQL, so the contract is asserted by reading the script: it must grant exactly the
/// Opening operation, to the capabilities that already hold the operational ones, idempotently,
/// and never to a warehouse that is already Initialized - the first Opening post flips the
/// warehouse to Initialized and it can never be opened again.
/// </summary>
public sealed class QaWarehouseCapabilitySeedTests
{
    private static readonly string[] SeededOperationNames = [OperationType.Opening.ToString()];
    private static readonly string[] OperationalOperationNames = ["Receiving", "Issue", "Transfer"];

    [Fact]
    public void QaSeed_ShouldGrant_TheOpeningOperation_ToTheCapabilitiesThatHoldTheOperationalOnes()
    {
        string script = ReadSeedScript();

        SeededOperations(script).ShouldBe(
            SeededOperationNames,
            "the QA seed must grant the Opening operation and nothing else");

        OperationalOperations(script).ShouldBe(
            OperationalOperationNames,
            "the QA seed must target the capabilities that already hold the operational operations");
    }

    [Fact]
    public void QaSeed_ShouldNotFail_OnAnExistingRow_AndShouldSkipInitializedWarehouses()
    {
        string script = ReadSeedScript();

        Regex.IsMatch(
            script,
            @"ON CONFLICT\s*\(\s*capability_id\s*,\s*operation_type\s*\)\s*DO NOTHING",
            RegexOptions.IgnoreCase).ShouldBeTrue(
            "the QA seed must not fail when the row already exists");

        Regex.IsMatch(script, @"warehouse_initialization_states", RegexOptions.IgnoreCase).ShouldBeTrue(
            "the QA seed must look at the initialization state of the warehouse");

        Regex.IsMatch(script, @"status\s*=\s*'Initialized'", RegexOptions.IgnoreCase).ShouldBeTrue(
            "the QA seed must never grant Opening to a warehouse that is already Initialized");
    }

    [Fact]
    public void OpeningOperation_MustStay_TheOrdinalTheApiPosts()
    {
        // The API takes the operation type as an ordinal (POST .../operations { "operationType": 6 }),
        // so the enum order is a wire contract and not an implementation detail.
        ((int)OperationType.Opening).ShouldBe(6);
    }

    private static string ReadSeedScript() => File.ReadAllText(FindSeedScriptPath());

    private static string FindSeedScriptPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "scripts",
                "qa-seed-warehouse-capabilities.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"scripts/qa-seed-warehouse-capabilities.sql was not found above {AppContext.BaseDirectory}.");
    }

    private static string[] SeededOperations(string script)
    {
        Match insert = Regex.Match(
            script,
            @"INSERT\s+INTO\s+public\.warehouse_capability_operations\b(?<body>[\s\S]*?)FROM\s+public\.warehouse_capabilities",
            RegexOptions.IgnoreCase);
        insert.Success.ShouldBeTrue("the QA seed must insert into warehouse_capability_operations");

        return Regex.Matches(insert.Groups["body"].Value, "'(?<operation>[A-Za-z]+)'")
            .Select(match => match.Groups["operation"].Value)
            .Distinct()
            .ToArray();
    }

    private static string[] OperationalOperations(string script)
    {
        Match operational = Regex.Match(
            script,
            @"operation_type\s+IN\s*\((?<list>[^)]*)\)",
            RegexOptions.IgnoreCase);
        operational.Success.ShouldBeTrue(
            "the QA seed must select the capabilities that already hold the operational operations");

        return Regex.Matches(operational.Groups["list"].Value, "'(?<operation>[A-Za-z]+)'")
            .Select(match => match.Groups["operation"].Value)
            .ToArray();
    }
}
