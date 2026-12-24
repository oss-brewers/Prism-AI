using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Models
{
    /// <inheritdoc />
    public partial class Usage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "usage_daily",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    feature = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    instance = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    calls = table.Column<long>(type: "bigint", nullable: false),
                    failures = table.Column<long>(type: "bigint", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cached_tokens = table.Column<long>(type: "bigint", nullable: false),
                    reasoning_tokens = table.Column<long>(type: "bigint", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_usage_daily", x => new { x.workspace_id, x.day, x.kind, x.feature, x.provider, x.instance, x.model, x.user_id });
                });

            // The usage events (FR-MOD-014): partitioned by month, three months of partitions made now and a default one for
            // any month not made yet; the scheduler role keeps them, and drops the months beyond the retention (WP-2.7).
            migrationBuilder.Sql("CREATE SEQUENCE usage_events_sequence;");
            migrationBuilder.Sql("""
                CREATE TABLE usage_events (
                    id bigint NOT NULL DEFAULT nextval('usage_events_sequence'),
                    occurred_at timestamp with time zone NOT NULL,
                    workspace_id uuid NOT NULL,
                    user_id uuid NULL,
                    kind character varying(30) NOT NULL,
                    feature character varying(100) NULL,
                    resource_id character varying(200) NULL,
                    provider character varying(100) NOT NULL,
                    instance character varying(100) NULL,
                    model character varying(200) NULL,
                    input_tokens bigint NOT NULL,
                    output_tokens bigint NOT NULL,
                    cached_tokens bigint NOT NULL,
                    reasoning_tokens bigint NOT NULL,
                    units double precision NOT NULL,
                    duration_ms bigint NOT NULL,
                    outcome character varying(10) NOT NULL,
                    CONSTRAINT pk_usage_events PRIMARY KEY (id, occurred_at)
                ) PARTITION BY RANGE (occurred_at);
                """);
            migrationBuilder.CreateMonthlyPartitions("usage_events", 3);
            migrationBuilder.Sql("CREATE TABLE usage_events_default PARTITION OF usage_events DEFAULT;");
            migrationBuilder.Sql("CREATE INDEX ix_usage_events_workspace_id_occurred_at ON usage_events (workspace_id, occurred_at);");
            migrationBuilder.EnableWorkspaceRls("usage_events");
            migrationBuilder.EnableWorkspaceRls("usage_daily");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "usage_daily");

            migrationBuilder.DropTable(
                name: "usage_events");

            migrationBuilder.Sql("DROP SEQUENCE IF EXISTS usage_events_sequence;");
        }
    }
}
