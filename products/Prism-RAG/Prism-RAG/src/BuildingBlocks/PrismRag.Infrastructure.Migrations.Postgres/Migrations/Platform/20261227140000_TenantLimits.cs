using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Platform.Infrastructure;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform
{
    /// <summary>
    /// The quotas cut to the tenant's limits (C3.5): a limit of concurrent runs becomes one of concurrent ingestion, and the
    /// monthly limits of pages and tokens go with their counters and their platform defaults.
    /// </summary>
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261227140000_TenantLimits")]
    public partial class TenantLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE quotas SET kind = 'ConcurrentIngestion' WHERE kind = 'ConcurrentRuns';
                DELETE FROM quotas WHERE kind IN ('PagesPerMonth', 'TokensPerMonth');
                DELETE FROM quota_usage WHERE kind IN ('PagesPerMonth', 'TokensPerMonth', 'ConcurrentRuns');
                UPDATE platform_settings SET key = 'quota.default_concurrent_ingestion' WHERE key = 'quota.default_concurrent_runs';
                DELETE FROM platform_settings WHERE key IN ('quota.default_pages_per_month', 'quota.default_tokens_per_month');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE quotas SET kind = 'ConcurrentRuns' WHERE kind = 'ConcurrentIngestion';
                UPDATE platform_settings SET key = 'quota.default_concurrent_runs' WHERE key = 'quota.default_concurrent_ingestion';
                """);
        }
    }
}
