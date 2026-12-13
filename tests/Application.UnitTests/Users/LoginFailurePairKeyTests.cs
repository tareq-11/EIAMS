using Application.Users.Login;
using Domain.Users;

namespace Application.UnitTests.Users;

public sealed class LoginFailurePairKeyTests
{
    [Fact]
    public void Create_ShouldNormalizeUsernameAndIpv4MappedIpv6()
    {
        string canonical = LoginFailurePairKey.Create("test", "192.0.2.10").Value;
        string mapped = LoginFailurePairKey.Create("  ＴＥＳＴ  ", "::ffff:192.0.2.10").Value;

        canonical.ShouldBe(mapped);
        canonical.Length.ShouldBe(64);
    }

    [Fact]
    public void Create_ShouldIsolateDifferentUsernamesAndClientAddresses()
    {
        string baseline = LoginFailurePairKey.Create("alice", "192.0.2.10").Value;

        LoginFailurePairKey.Create("bob", "192.0.2.10").Value.ShouldNotBe(baseline);
        LoginFailurePairKey.Create("alice", "192.0.2.11").Value.ShouldNotBe(baseline);
        LoginFailurePairKey.Create("alice", "not-an-ip").Value.ShouldBe(LoginFailurePairKey.Create("alice", null).Value);
    }

    [Fact]
    public void Create_ShouldRejectAnUnboundedNormalizedUsername()
    {
        SharedKernel.Result<string> result =
            LoginFailurePairKey.Create(new string('a', LoginFailurePairKey.MaximumUsernameLength + 1), "192.0.2.1");

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.UsernameTooLong);
    }
}
