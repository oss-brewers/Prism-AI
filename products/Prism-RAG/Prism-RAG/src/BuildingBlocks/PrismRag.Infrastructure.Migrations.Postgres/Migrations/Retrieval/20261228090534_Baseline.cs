using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Retrieval;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "evaluation_sets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                cases = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_evaluation_sets", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "saved_queries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                question = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                settings = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_saved_queries", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "evaluation_runs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                set_id = table.Column<Guid>(type: "uuid", nullable: false),
                settings = table.Column<string>(type: "jsonb", nullable: false),
                metrics = table.Column<string>(type: "jsonb", nullable: false),
                cases = table.Column<string>(type: "jsonb", nullable: false),
                strategy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: "hybrid"),
                template = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                answers = table.Column<string>(type: "jsonb", nullable: true),
                cost = table.Column<string>(type: "jsonb", nullable: true),
                ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_evaluation_runs", x => x.id);
                table.ForeignKey(
                    name: "fk_evaluation_runs_evaluation_sets_set_id",
                    column: x => x.set_id,
                    principalTable: "evaluation_sets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_evaluation_runs_set_id_ran_at",
            table: "evaluation_runs",
            columns: new[] { "set_id", "ran_at" });

        migrationBuilder.CreateIndex(
            name: "ix_evaluation_sets_tenant_id_dataset_id",
            table: "evaluation_sets",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.CreateIndex(
            name: "ix_saved_queries_tenant_id_dataset_id",
            table: "saved_queries",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.EnableTenantIsolation(
            "evaluation_sets",
            "evaluation_runs",
            "saved_queries");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "evaluation_runs");

        migrationBuilder.DropTable(
            name: "saved_queries");

        migrationBuilder.DropTable(
            name: "evaluation_sets");
    }
}
