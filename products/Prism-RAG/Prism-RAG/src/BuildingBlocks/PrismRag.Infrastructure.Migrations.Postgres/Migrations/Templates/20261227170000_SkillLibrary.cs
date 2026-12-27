using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;
using NpgsqlTypes;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Templates;

/// <summary>
/// The skill library (work package C4.6; L02, section 4): a tenant's skills, their versions and the versions' files, whose
/// contents are in the blob store by their hash. Built-in skills ship in the Templates module and are not rows.
/// </summary>
public partial class SkillLibrary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "skills",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                description = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                owner_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                sharing = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                latest_version = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                search = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true, computedColumnSql: "to_tsvector('simple', name || ' ' || description)", stored: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_skills", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "skill_versions",
            columns: table => new
            {
                skill_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                label = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                front_matter = table.Column<string>(type: "jsonb", nullable: false),
                instructions_tokens = table.Column<int>(type: "integer", nullable: false),
                has_scripts = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_skill_versions", x => new { x.skill_id, x.version });
                table.ForeignKey(
                    name: "fk_skill_versions_skills_skill_id",
                    column: x => x.skill_id,
                    principalTable: "skills",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "skill_files",
            columns: table => new
            {
                skill_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                path = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                media_type = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                tokens = table.Column<int>(type: "integer", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_skill_files", x => new { x.skill_id, x.version, x.path });
                table.ForeignKey(
                    name: "fk_skill_files_skill_versions_skill_id_version",
                    columns: x => new { x.skill_id, x.version },
                    principalTable: "skill_versions",
                    principalColumns: new[] { "skill_id", "version" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_skills_search",
            table: "skills",
            column: "search")
            .Annotation("Npgsql:IndexMethod", "gin");

        migrationBuilder.CreateIndex(
            name: "ix_skills_tenant_id_name",
            table: "skills",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.Sql("""
            ALTER TABLE skills ADD CONSTRAINT ck_skills_name CHECK (name ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$');
            ALTER TABLE skills ADD CONSTRAINT ck_skills_sharing CHECK (sharing IN ('private','tenant'));
            ALTER TABLE skill_files ADD CONSTRAINT ck_skill_files_path CHECK (path !~ '(^|/)\.\.(/|$)' AND path !~ '^/');
            ALTER TABLE skill_files ADD CONSTRAINT ck_skill_files_role CHECK (role IN ('skill','resource','script'));
            """);

        migrationBuilder.EnableTenantRls("skills");
        migrationBuilder.EnableTenantRls("skill_versions");
        migrationBuilder.EnableTenantRls("skill_files");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "skill_files");

        migrationBuilder.DropTable(
            name: "skill_versions");

        migrationBuilder.DropTable(
            name: "skills");
    }
}
