using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Infrastructure;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:PostgresExtension:citext", ",,")
            .Annotation("Npgsql:PostgresExtension:ltree", ",,")
            .Annotation("Npgsql:PostgresExtension:pgcrypto", ",,")
            .Annotation("Npgsql:PostgresExtension:vector", ",,");

        // The application role: it reads and writes rows and owns no table, so that row-level security is forced on it
        // (L02, section 2). It comes first: its default privileges reach only the tables created after it.
        migrationBuilder.CreateApplicationRole();

        migrationBuilder.CreateTable(
            name: "idempotency_records",
            columns: table => new
            {
                principal = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                status = table.Column<int>(type: "integer", nullable: true),
                body = table.Column<string>(type: "jsonb", nullable: true),
                location = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_idempotency_records", x => new { x.principal, x.key });
            });

        migrationBuilder.CreateTable(
            name: "inbox_messages",
            columns: table => new
            {
                consumer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                message_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_inbox_messages", x => new { x.consumer, x.message_id });
            });

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                sequence = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                destination = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                trace_parent = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                ordering_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                dead_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_outbox_messages", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "schema_info",
            columns: table => new
            {
                component = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_schema_info", x => x.component);
            });

        migrationBuilder.CreateIndex(
            name: "ix_idempotency_records_created_at",
            table: "idempotency_records",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_next_attempt_at_sequence",
            table: "outbox_messages",
            columns: new[] { "next_attempt_at", "sequence" },
            filter: "dispatched_at IS NULL AND dead_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_ordering_key_sequence",
            table: "outbox_messages",
            columns: new[] { "ordering_key", "sequence" },
            filter: "dispatched_at IS NULL AND dead_at IS NULL");

        // schema_info is written by the migrator only.
        migrationBuilder.MakeReadOnlyForApplication("schema_info");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "idempotency_records");

        migrationBuilder.DropTable(
            name: "inbox_messages");

        migrationBuilder.DropTable(
            name: "outbox_messages");

        migrationBuilder.DropTable(
            name: "schema_info");

        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:PostgresExtension:citext", ",,")
            .OldAnnotation("Npgsql:PostgresExtension:ltree", ",,")
            .OldAnnotation("Npgsql:PostgresExtension:pgcrypto", ",,")
            .OldAnnotation("Npgsql:PostgresExtension:vector", ",,");

        migrationBuilder.DropApplicationRoleDefaults();
    }
}
