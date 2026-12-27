using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Ingestion.Infrastructure;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Ingestion;

/// <summary>
/// C3.6: an ingestion run names the job that ran it, not a workflow run, which no longer exists: <c>workflow_run_id</c> is
/// replaced by <c>job_id</c>. The old ids named workflow runs that are gone, so they are not carried over.
/// </summary>
[DbContext(typeof(IngestionDbContext))]
[Migration("20261227100000_JobIds")]
public partial class JobIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "workflow_run_id", table: "ingestion_runs");
        migrationBuilder.AddColumn<string>(name: "job_id", table: "ingestion_runs", type: "character varying(64)", maxLength: 64, nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "job_id", table: "ingestion_runs");
        migrationBuilder.AddColumn<System.Guid>(name: "workflow_run_id", table: "ingestion_runs", type: "uuid", nullable: true);
    }
}
