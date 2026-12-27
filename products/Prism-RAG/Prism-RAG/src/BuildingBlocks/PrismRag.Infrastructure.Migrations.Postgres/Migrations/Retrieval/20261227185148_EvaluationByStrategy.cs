using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Retrieval;

/// <inheritdoc />
public partial class EvaluationByStrategy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "answers",
            table: "evaluation_runs",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cost",
            table: "evaluation_runs",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "strategy",
            table: "evaluation_runs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "hybrid");

        migrationBuilder.AddColumn<string>(
            name: "template",
            table: "evaluation_runs",
            type: "character varying(300)",
            maxLength: 300,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "answers",
            table: "evaluation_runs");

        migrationBuilder.DropColumn(
            name: "cost",
            table: "evaluation_runs");

        migrationBuilder.DropColumn(
            name: "strategy",
            table: "evaluation_runs");

        migrationBuilder.DropColumn(
            name: "template",
            table: "evaluation_runs");
    }
}
