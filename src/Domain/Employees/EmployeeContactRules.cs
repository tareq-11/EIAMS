using System.Text.RegularExpressions;

namespace Domain.Employees;

/// <summary>
/// Canonicalisation rules for the two employee contact fields. Kept in the Domain so the
/// application validators, the handlers and any future import path all produce the SAME stored
/// value. The backend is the final reference for format (approved decision K-4 / E3 / F3-F5).
/// </summary>
public static partial class EmployeeContactRules
{
    /// <summary>Maximum stored length of the normalised e-mail address (mirrors users.email).</summary>
    public const int EmailMaxLength = 256;

    /// <summary>Maximum stored length of a canonical Syrian mobile number.</summary>
    public const int PhoneMaxLength = 14; // "+963" + 9 digits

    /// <summary>
    /// Accepted input shapes: international "+9639XXXXXXXX", national "09XXXXXXXX" (leading zero
    /// optional) or the bare local "9XXXXXXXX". Separators (spaces and dashes) are stripped before
    /// the match. The mobile prefix is 9, the next digit is 3-9 (Syrian mobile plan).
    /// </summary>
    public const string PhoneInputPattern = @"^(\+963|0?)9[3-9]\d{7}$";

    [GeneratedRegex(PhoneInputPattern, RegexOptions.CultureInvariant)]
    private static partial Regex PhoneRegex();

    /// <summary>Trim and lower-case an e-mail; an empty value becomes NULL (decision E2/E10).</summary>
    public static string? NormalizeEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

#pragma warning disable CA1308
        return value.Trim().ToLowerInvariant();
#pragma warning restore CA1308
    }

    /// <summary>
    /// Strip spaces and dashes, validate against <see cref="PhoneInputPattern"/> and return the
    /// canonical international form "+9639XXXXXXXX". Returns NULL when the input is empty or
    /// does not match — validators reject such input before the handler runs.
    /// </summary>
    public static string? NormalizePhone(string? value) =>
        TryNormalizePhone(value, out string? canonical) ? canonical : null;

    public static bool IsValidPhone(string? value) => TryNormalizePhone(value, out _);

    public static bool TryNormalizePhone(string? value, out string? canonical)
    {
        canonical = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string stripped = value
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("\t", string.Empty, StringComparison.Ordinal);

        if (!PhoneRegex().IsMatch(stripped))
        {
            return false;
        }

        string local = stripped;
        if (stripped.StartsWith("+963", StringComparison.Ordinal))
        {
            local = stripped[4..];
        }
        else if (stripped.StartsWith('0'))
        {
            local = stripped[1..];
        }

        canonical = "+963" + local;
        return true;
    }
}
