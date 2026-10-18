using Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Application.UnitTests.Authorization;

public sealed class PermissionAuthorizationPolicyProviderConcurrencyTests
{
    private const string AnyPermissionPolicyName = "any:count.plan|count.complete";
    private const string PlainPermission = "count.plan";
    private const string UnknownPolicyName = "concurrency.unseen";

    [Fact]
    public async Task GetPolicyAsync_ShouldResolveUnknownPolicyFromManyConcurrentCallersOnOneProvider()
    {
        AuthorizationOptions options = new();
        PermissionAuthorizationPolicyProvider provider = new(Options.Create(options));

        const int callerCount = 64;
        var policies = new AuthorizationPolicy?[callerCount];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task> callers = new(callerCount);
        for (int i = 0; i < callerCount; i++)
        {
            int index = i;
            callers.Add(Task.Run(async () =>
            {
                await release.Task;
                policies[index] = await provider.GetPolicyAsync(policyName: UnknownPolicyName);
            }));
        }

        release.SetResult();
        await Task.WhenAll(callers);

        policies.ShouldNotContain((AuthorizationPolicy?)null);
        policies.All(p => ReferenceEquals(p, policies[0])).ShouldBeTrue();

        AuthorizationPolicy? registered = options.GetPolicy(UnknownPolicyName);
        registered.ShouldNotBeNull();
        registered.ShouldBeSameAs(policies[0]);
    }

    [Fact]
    public async Task GetPolicyAsync_ShouldResolveUnknownPolicyAcrossConcurrentTransientProviderInstances()
    {
        // DI registers PermissionAuthorizationPolicyProvider transiently, so real requests
        // race using independent instances over one shared AuthorizationOptions. Each round
        // reproduces that: a name unknown at round start, one fresh instance per caller,
        // and every caller released at once against the same shared options.
        const int roundCount = 40;
        const int callersPerRound = 24;

        for (int round = 0; round < roundCount; round++)
        {
            AuthorizationOptions options = new();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var policies = new AuthorizationPolicy?[callersPerRound];
            List<Task> callers = new(callersPerRound);
            for (int i = 0; i < callersPerRound; i++)
            {
                int index = i;
                PermissionAuthorizationPolicyProvider provider = new(Options.Create(options));
                callers.Add(Task.Run(async () =>
                {
                    await release.Task;
                    policies[index] = await provider.GetPolicyAsync(UnknownPolicyName);
                }));
            }

            release.SetResult();
            await Task.WhenAll(callers);

            policies.All(p => p is not null).ShouldBeTrue($"round {round}: a caller returned no policy");
            policies.All(p => ReferenceEquals(p, policies[0]))
                .ShouldBeTrue($"round {round}: callers received different policy instances");

            AuthorizationPolicy? registered = options.GetPolicy(UnknownPolicyName);
            registered.ShouldNotBeNull($"round {round}: policy was not registered in options");
            registered.ShouldBeSameAs(
                policies[0],
                $"round {round}: registered policy is not the resolved one");
        }
    }

    [Fact]
    public async Task GetPolicyAsync_ShouldParseAnyPolicyAndPlainPermissionPolicy()
    {
        PermissionAuthorizationPolicyProvider provider = new(Options.Create(new AuthorizationOptions()));

        AuthorizationPolicy? anyPolicy = await provider.GetPolicyAsync(AnyPermissionPolicyName);
        anyPolicy.ShouldNotBeNull();
        AnyPermissionRequirement anyRequirement = anyPolicy.Requirements.Single().ShouldBeOfType<AnyPermissionRequirement>();
        anyRequirement.Permissions.ShouldBe(["count.plan", "count.complete"]);

        AuthorizationPolicy? plainPolicy = await provider.GetPolicyAsync(PlainPermission);
        plainPolicy.ShouldNotBeNull();
        PermissionRequirement plainRequirement = plainPolicy.Requirements.Single().ShouldBeOfType<PermissionRequirement>();
        plainRequirement.Permission.ShouldBe(PlainPermission);
    }
}
