using System.Net;
using System.Security.Cryptography;
using System.Text;
using Domain.Users;

namespace Application.Users.Login;

/// <summary>
/// Creates a bounded, deterministic pseudonymous key for one normalized username and IP pair.
/// </summary>
public static class LoginFailurePairKey
{
    public const int MaximumUsernameLength = 100;

    public static string Create(string username, string? trustedClientIp)
    {
        string normalizedUsername = User.NormalizeUsername(username);
        if (normalizedUsername.Length > MaximumUsernameLength)
        {
            throw new ArgumentOutOfRangeException(nameof(username), "Normalized username is longer than 100 characters.");
        }

        string normalizedIp = NormalizeIp(trustedClientIp);
        string pair = $"eiams-login-failure-v1\n{normalizedUsername.Length}\n{normalizedUsername}\n{normalizedIp}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pair)));
    }

    private static string NormalizeIp(string? value)
    {
        if (!IPAddress.TryParse(value, out IPAddress? address))
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            // Scope identifiers are local interface metadata, not part of the remote client identity.
            address = new IPAddress(address.GetAddressBytes());
        }

        return address.ToString().ToUpperInvariant();
    }
}
