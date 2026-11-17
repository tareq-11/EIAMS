using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Infrastructure.Authorization;

internal sealed class PermissionAuthorizationPolicyProvider : DefaultAuthorizationPolicyProvider
{
    // DI registers this provider transiently, so no per-instance lock or cache can give
    // mutual exclusion: the contended resource is the shared singleton
    // AuthorizationOptions.PolicyMap, a plain Dictionary without any synchronization.
    private static readonly object PolicyMapGate = new();

    private readonly AuthorizationOptions _authorizationOptions;

    public PermissionAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options)
        : base(options)
    {
        _authorizationOptions = options.Value;
    }

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        AuthorizationPolicy? policy = await base.GetPolicyAsync(policyName);

        if (policy is not null)
        {
            return policy;
        }

        // GetPolicyAsync runs on every authorization check; concurrent nor-yet-registered
        // policy names must not mutate PolicyMap in parallel.
        lock (PolicyMapGate)
        {
            // Another provider instance may have registered the policy between our base
            // read and this lock, so re-check before building to prevent a double add.
            if (_authorizationOptions.GetPolicy(policyName) is AuthorizationPolicy existing)
            {
                return existing;
            }

            AuthorizationPolicy permissionPolicy = new AuthorizationPolicyBuilder()
                .AddRequirements(CreateRequirement(policyName))
                .Build();

            _authorizationOptions.AddPolicy(policyName, permissionPolicy);

            return permissionPolicy;
        }
    }

    private static IAuthorizationRequirement CreateRequirement(string policyName)
    {
        if (policyName.StartsWith("any:", StringComparison.Ordinal))
        {
            string[] permissions = policyName[4..].Split('|', StringSplitOptions.RemoveEmptyEntries);
            return new AnyPermissionRequirement(permissions);
        }

        return new PermissionRequirement(policyName);
    }
}
