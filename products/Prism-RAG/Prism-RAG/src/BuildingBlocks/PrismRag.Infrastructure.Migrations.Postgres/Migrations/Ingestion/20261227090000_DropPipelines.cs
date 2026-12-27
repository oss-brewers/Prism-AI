using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Ingestion.Infrastructure;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Ingestion;

/// <summary>
/// C3.2: custom canvas pipelines end. Their drafts and published versions leave with the canvas for Prism AI Studio, and
/// every dataset runs the built-in stages of its template; the Knowledge module's migration <c>BuiltInPipelinesOnly</c>
/// unpins the datasets that named a version. Nothing was released, so the pipelines are not carried over.
/// </summary>
[DbContext(typeof(IngestionDbContext))]
[Migration("20261227090000_DropPipelines")]
public partial class DropPipelines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS pipeline_versions CASCADE;
            DROP TABLE IF EXISTS pipelines CASCADE;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The pipelines cannot be restored; going down leaves them absent.
    }
}
