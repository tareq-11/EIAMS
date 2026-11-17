using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Authentication;

internal sealed class LoginFailureCounterConfiguration : IEntityTypeConfiguration<LoginFailureCounter>
{
    public void Configure(EntityTypeBuilder<LoginFailureCounter> builder)
    {
        builder.HasKey(counter => counter.PairKey);
        builder.Property(counter => counter.PairKey).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(counter => counter.FailedCount).IsRequired();
        builder.Property(counter => counter.WindowStartedAtUtc).IsRequired();
        builder.Property(counter => counter.ExpiresAtUtc).IsRequired();
        builder.Property(counter => counter.UpdatedAtUtc).IsRequired();
        builder.HasIndex(counter => counter.ExpiresAtUtc);
        builder.ToTable("login_failure_counters", table =>
        {
            table.HasCheckConstraint("ck_login_failure_counters_pair_key_length", "length(pair_key) = 64");
            table.HasCheckConstraint("ck_login_failure_counters_failed_count", "failed_count > 0");
            table.HasCheckConstraint("ck_login_failure_counters_window", "expires_at_utc > window_started_at_utc");
        });
    }
}
