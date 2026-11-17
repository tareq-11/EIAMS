namespace Domain.Users;

/// <summary>
/// Persistent failure state for a normalized username/IP pair. Pair keys are opaque hashes; this
/// record intentionally has no relationship to a user because unknown usernames count as well.
/// </summary>
public sealed class LoginFailureCounter
{
    private LoginFailureCounter()
    {
    }

    public string PairKey { get; private set; } = string.Empty;

    public DateTime WindowStartedAtUtc { get; private set; }

    public int FailedCount { get; private set; }

    public DateTime ExpiresAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public static LoginFailureCounter Start(string pairKey, DateTime nowUtc, TimeSpan window) => new()
    {
        PairKey = pairKey,
        WindowStartedAtUtc = nowUtc,
        FailedCount = 1,
        ExpiresAtUtc = nowUtc.Add(window),
        UpdatedAtUtc = nowUtc
    };

    public bool IsBlocked(DateTime nowUtc, int maximumFailures) =>
        ExpiresAtUtc > nowUtc && FailedCount >= maximumFailures;

    public void RecordFailure(DateTime nowUtc, TimeSpan window)
    {
        if (nowUtc >= ExpiresAtUtc)
        {
            WindowStartedAtUtc = nowUtc;
            FailedCount = 1;
            ExpiresAtUtc = nowUtc.Add(window);
            UpdatedAtUtc = nowUtc;
            return;
        }

        FailedCount++;
        UpdatedAtUtc = nowUtc;
    }
}
