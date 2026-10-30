using Application.Users.Login;

namespace Application.UnitTests.Users;

public sealed class LoginFailurePairKeyTests
{
    [Fact]
    public void Create_ShouldNormalizeUsernameAndIpv4MappedIpv6()
    {
        string canonical = LoginFailurePairKey.Create("test", "192.0.2.10");
        string mapped = LoginFailurePairKey.Create("  ＴＥＳＴ  ", "::ffff:192.0.2.10");

        canonical.ShouldBe(mapped);
        canonical.Length.ShouldBe(64);
    }

    [Fact]
    public void Create_ShouldIsolateDifferentUsernamesAndClientAddresses()
    {
        string baseline = LoginFailurePairKey.Create("alice", "192.0.2.10");

        LoginFailurePairKey.Create("bob", "192.0.2.10").ShouldNotBe(baseline);
        LoginFailurePairKey.Create("alice", "192.0.2.11").ShouldNotBe(baseline);
        LoginFailurePairKey.Create("alice", "not-an-ip").ShouldBe(LoginFailurePairKey.Create("alice", null));
    }

    [Fact]
    public void Create_ShouldRejectAnUnboundedNormalizedUsername()
    {
        Should.Throw<ArgumentOutOfRangeException>(() =>
            LoginFailurePairKey.Create(new string('a', LoginFailurePairKey.MaximumUsernameLength + 1), "192.0.2.1"));
    }
}
