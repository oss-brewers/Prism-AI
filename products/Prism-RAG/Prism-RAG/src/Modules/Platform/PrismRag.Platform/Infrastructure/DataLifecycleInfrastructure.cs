using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Platform.Domain;

namespace PrismRag.Platform.Infrastructure;

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class QuotaLimitConfiguration : IEntityTypeConfiguration<QuotaLimit>
{
    public void Configure(EntityTypeBuilder<QuotaLimit> builder)
    {
        builder.ToTable("quotas");
        builder.HasKey(limit => new { limit.WorkspaceId, limit.Kind });
        builder.Property(limit => limit.Kind).HasConversion<string>().HasMaxLength(20);
    }
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class QuotaCounterConfiguration : IEntityTypeConfiguration<QuotaCounter>
{
    public void Configure(EntityTypeBuilder<QuotaCounter> builder)
    {
        builder.ToTable("quota_usage");
        builder.HasKey(counter => new { counter.WorkspaceId, counter.Kind, counter.PeriodStart });
        builder.Property(counter => counter.Kind).HasConversion<string>().HasMaxLength(20);
    }
}
