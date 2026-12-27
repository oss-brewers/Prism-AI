using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Knowledge.Infrastructure;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Knowledge
{
    /// <summary>
    /// C3.2: a dataset no longer pins a custom pipeline's version. Each dataset whose parsing mode names one runs the built-in
    /// stages of its template from now on; the migration says so for each, in the migrator's log, and removes the pin. No
    /// released installation has such a dataset.
    /// </summary>
    [DbContext(typeof(KnowledgeDbContext))]
    [Migration("20261227090000_BuiltInPipelinesOnly")]
    public partial class BuiltInPipelinesOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE pinned record;
                BEGIN
                    FOR pinned IN SELECT id, parsing_mode->>'pipelineVersionId' AS version FROM datasets
                                  WHERE parsing_mode ? 'pipelineVersionId' AND jsonb_typeof(parsing_mode->'pipelineVersionId') = 'string'
                    LOOP
                        RAISE NOTICE 'The dataset % pinned the custom pipeline version %; it runs the built-in stages of its template from now on.', pinned.id, pinned.version;
                    END LOOP;
                    UPDATE datasets SET parsing_mode = parsing_mode - 'pipelineVersionId' WHERE parsing_mode ? 'pipelineVersionId';
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The pins cannot be restored: the versions they named are gone.
        }
    }
}
