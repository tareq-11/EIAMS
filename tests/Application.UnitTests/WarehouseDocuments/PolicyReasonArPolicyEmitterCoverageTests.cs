using System.Text.RegularExpressions;
using Application.Abstractions.Policy;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// Every error code the document-policy pipeline can carry into <see cref="PolicyReasonAr"/> must
/// have a catalogue entry, so an unmapped code fails here instead of shipping the generic
/// <see cref="PolicyReasonAr.Unmapped"/> sentence ("تعذّر عرض سبب هذا القيد…") to a user — that is
/// exactly how <c>Disposals.ReversalNotAllowed</c> once reached a posted disposal's policy response.
///
/// The required set is DERIVED from the code, not hand-listed: it scans the GetPolicy handler
/// source for (a) the literal codes it composes itself and (b) every static Error factory it
/// invokes, resolved to that factory member's code literal in the domain source. A future
/// <c>AddBlocker</c> source, literal or factory method whose code lacks a catalogue entry fails
/// this test. Producers whose Error reaches the handler only through an interface (submission
/// validators, freeze/capability guards) are outside this scan; their sentences are covered by the
/// behavioural policy tests instead.
/// </summary>
public sealed class PolicyReasonArPolicyEmitterCoverageTests
{
    [Fact]
    public void PolicyReasonAr_ShouldMap_EveryErrorCodeThePolicyHandlerCanEmit()
    {
        string root = FindRepositoryRoot();
        string handlerSource = File.ReadAllText(
            Path.Combine(root, "src", "Application", "WarehouseDocuments", "GetPolicy", "GetWarehouseDocumentPolicyQueryHandler.cs"));

        var requiredCodes = new SortedSet<string>(StringComparer.Ordinal);
        // Dotted machine codes the handler composes as string literals.
        foreach (Match literal in Regex.Matches(handlerSource, "(?<=\")([A-Za-z][A-Za-z0-9]*(?:\\.[A-Za-z][A-Za-z0-9]*)+)(?=\")"))
        {
            requiredCodes.Add(literal.Groups[1].Value);
        }

        // Bare UPPER_SNAKE codes it composes for AddEvaluatedAction/AddSimpleAction.
        foreach (Match literal in Regex.Matches(handlerSource, "(?<=\")([A-Z][A-Z0-9_]*)(?=\")"))
        {
            if (literal.Groups[1].Value.Contains('_'))
            {
                requiredCodes.Add(literal.Groups[1].Value);
            }
        }

        // Error factory methods the handler invokes (every AddBlocker argument type the policy
        // endpoint can set on the wire): resolve that member's code literal from its own class file.
        foreach (Match factory in Regex.Matches(handlerSource, @"\b([A-Z][A-Za-z0-9]*Errors)\.([A-Za-z0-9_]+)\s*\("))
        {
            string className = factory.Groups[1].Value;
            string methodName = factory.Groups[2].Value;
            string classSource = File.ReadAllText(FindErrorClassFile(root, className));
            string code = ErrorMemberCode(classSource, className, methodName);
            requiredCodes.Add(code);
        }

        requiredCodes.ShouldNotBeEmpty();

        var unmapped = requiredCodes
            .Where(code => PolicyReasonAr.For(code) == PolicyReasonAr.Unmapped)
            .ToList();
        unmapped.ShouldBeEmpty(
            $"every code the GetPolicy handler can emit needs a PolicyReasonAr entry; "
            + $"{string.Join(", ", unmapped)} would ship the generic 'reason unavailable' sentence");
    }

    private static string ErrorMemberCode(string classSource, string className, string methodName)
    {
        // Each Error member spans from its declaration to the next static Error member
        // declaration; its first quoted dotted literal is the machine code it produces.
        var members = Regex
            .Matches(classSource, "(?:public|internal)\\s+static\\s+" +
                                  "(?:(?:readonly|virtual|override)\\s+)*Error\\s+([A-Za-z0-9_]+)")
            .Select(match => (name: match.Groups[1].Value, start: match.Index))
            .OrderBy(member => member.start)
            .ToList();

        (string name, int start)? target = members.FirstOrDefault(member => member.name == methodName);
        target.ShouldNotBeNull($"{className} declares a static Error member named {methodName}");

        int end = members
            .Where(member => member.start > target.Value.start)
            .Select(member => member.start)
            .Append(classSource.Length)
            .Min();
        string window = classSource[target.Value.start..end];

        Match code = Regex.Match(window, "\"([A-Za-z][A-Za-z0-9]*\\.[A-Za-z][A-Za-z0-9]*)\"");
        code.Success.ShouldBeTrue($"{className}.{methodName} must expose a quoted dotted machine code");
        return code.Groups[1].Value;
    }

    private static string FindErrorClassFile(string root, string className)
    {
        var matches = Directory
            .EnumerateFiles(Path.Combine(root, "src"), $"{className}.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();
        matches.Count.ShouldBe(1, $"{className}.cs must exist exactly once under src");
        return matches[0];
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CleanArchitectureTemplate.slnx")))
        {
            directory = directory.Parent;
        }

        return (directory ?? throw new InvalidOperationException("Repository root was not found."))
            .FullName;
    }
}
