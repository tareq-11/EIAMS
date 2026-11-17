namespace Application.Users.Login;

public sealed class LoginFailureProtectionOptions
{
    public const string SectionName = "Authentication:LoginFailureProtection";

    public int MaximumFailures { get; set; } = 5;

    public int WindowMinutes { get; set; } = 15;

    public bool CleanupEnabled { get; set; } = true;

    public TimeSpan CleanupInitialDelay { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);

    public int CleanupBatchSize { get; set; } = 500;

    public TimeSpan Window => TimeSpan.FromMinutes(WindowMinutes);
}
