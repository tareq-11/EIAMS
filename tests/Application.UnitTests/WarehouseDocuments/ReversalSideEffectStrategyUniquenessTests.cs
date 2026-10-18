using System.Reflection;
using Application.Abstractions.Posting;
using Domain.Common;
using Infrastructure.WarehouseDocuments;
using NSubstitute;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// <c>ReversalPostingStrategy.ResolveSideEffectContextAsync</c> resolves the side-effect strategy for
/// a source document type with <c>SingleOrDefault</c>, so the contract is "exactly one owner per
/// DocumentType". Two owners make every reversal of that type throw
/// <see cref="InvalidOperationException"/> - an HTTP 500 - and nothing else in the suite notices,
/// because the resolver is only reached on a real reversal. This guard makes the contract explicit
/// for every strategy the Infrastructure assembly ships.
/// </summary>
public sealed class ReversalSideEffectStrategyUniquenessTests
{
    [Fact]
    public void EveryDocumentType_Should_BeClaimedByAtMostOneReversalSideEffectStrategy()
    {
        IDocumentReversalSideEffectStrategy[] strategies = CreateStrategies();

        strategies.Length.ShouldBeGreaterThanOrEqualTo(4);

        string[] duplicates = strategies
            .SelectMany(strategy => strategy.DocumentTypes.Select(type =>
                $"{type}: {strategy.GetType().Name}"))
            .GroupBy(claim => claim[..claim.IndexOf(':')])
            .Where(group => group.Count() > 1)
            .Select(group => string.Join(" | ", group))
            .ToArray();

        duplicates.ShouldBeEmpty();

        // Guards against the reflection scan silently finding nothing if the strategies ever move
        // out of the scanned assembly: the two document types this suite reasons about must be
        // claimed by something.
        string[] claimedTypes = strategies
            .SelectMany(strategy => strategy.DocumentTypes)
            .Select(type => type.ToString())
            .Distinct()
            .ToArray();

        claimedTypes.ShouldContain(nameof(DocumentType.Receiving));
        claimedTypes.ShouldContain(nameof(DocumentType.Opening));
    }

    private static IDocumentReversalSideEffectStrategy[] CreateStrategies()
    {
        Type contract = typeof(IDocumentReversalSideEffectStrategy);

        Type[] implementations = typeof(ReceivingReversalGuardSideEffectStrategy).Assembly
            .GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false }
                           && contract.IsAssignableFrom(type))
            .ToArray();

        return implementations.Select(CreateStrategy).ToArray();
    }

    private static IDocumentReversalSideEffectStrategy CreateStrategy(Type implementation)
    {
        ConstructorInfo constructor = implementation.GetConstructors().Single();

        object?[] arguments = constructor.GetParameters()
            .Select(parameter => CreateSubstitute(parameter.ParameterType))
            .ToArray();

        return (IDocumentReversalSideEffectStrategy)constructor.Invoke(arguments);
    }

    /// <summary>
    /// NSubstitute exposes a single runtime type only through its one-argument generic
    /// <c>For</c>, and the strategies are discovered as runtime types, so the open generic is closed
    /// over each constructor parameter type.
    /// </summary>
    private static object CreateSubstitute(Type interfaceType) =>
        typeof(Substitute)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == "For"
                              && method.IsGenericMethodDefinition
                              && method.GetGenericArguments().Length == 1)
            .MakeGenericMethod(interfaceType)
            .Invoke(null, new object?[] { Array.Empty<object>() })!;
}
