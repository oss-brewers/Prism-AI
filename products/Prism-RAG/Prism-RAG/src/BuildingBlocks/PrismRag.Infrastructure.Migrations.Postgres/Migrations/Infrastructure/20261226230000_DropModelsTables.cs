using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Infrastructure
{
    /// <summary>
    /// C2.3: the platform's model gateway is removed, and with it the Models module's tables (provider instances, their
    /// models, default models, model groups and the usage the gateway metered) and the history of its migrations. Prism
    /// Gateway keeps models and their usage in its own schema. Nothing was released, so nothing is carried over.
    /// </summary>
    [DbContext(typeof(InfrastructureDbContext))]
    [Migration("20261226230000_DropModelsTables")]
    public partial class DropModelsTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS instance_models CASCADE;
                DROP TABLE IF EXISTS default_models CASCADE;
                DROP TABLE IF EXISTS model_groups CASCADE;
                DROP TABLE IF EXISTS provider_instances CASCADE;
                DROP TABLE IF EXISTS usage_daily CASCADE;
                DROP TABLE IF EXISTS usage_events CASCADE;
                """);
            migrationBuilder.Sql($"DROP TABLE IF EXISTS \"{MigrationsHistory.TableFor(ModuleContexts.ModelsModule)}\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The tables' data cannot be restored; going down leaves them absent.
        }
    }
}
