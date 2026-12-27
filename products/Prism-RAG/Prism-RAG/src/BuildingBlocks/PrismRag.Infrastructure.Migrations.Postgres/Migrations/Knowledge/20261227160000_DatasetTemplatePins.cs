using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Knowledge;

/// <summary>
/// A dataset's ordered ingestion template pins and a document's own pin (work package C4.4; L02, section 3). A dataset
/// without pins ingests with its parsing mode, so no row is written here: nothing a dataset ingests changes.
/// </summary>
public partial class DatasetTemplatePins : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "template_version_id",
            table: "documents",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "dataset_templates",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                template_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dataset_templates", x => x.id);
                table.ForeignKey(
                    name: "fk_dataset_templates_datasets_dataset_id",
                    column: x => x.dataset_id,
                    principalTable: "datasets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_dataset_templates_dataset_id_position",
            table: "dataset_templates",
            columns: new[] { "dataset_id", "position" },
            unique: true);

        migrationBuilder.EnableTenantRls("dataset_templates");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "dataset_templates");

        migrationBuilder.DropColumn(
            name: "template_version_id",
            table: "documents");
    }
}
