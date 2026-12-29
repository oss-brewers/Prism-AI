using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;
using NpgsqlTypes;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Templates;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "skills",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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
            name: "templates",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                owner_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                sharing = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                draft = table.Column<string>(type: "jsonb", nullable: true),
                draft_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                draft_updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                draft_updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                latest_version = table.Column<int>(type: "integer", nullable: true),
                current_version = table.Column<int>(type: "integer", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_templates", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "skill_versions",
            columns: table => new
            {
                skill_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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
            name: "template_versions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                template_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                identity = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                document = table.Column<string>(type: "jsonb", nullable: false),
                source = table.Column<string>(type: "jsonb", nullable: false),
                refs = table.Column<string>(type: "jsonb", nullable: false),
                state = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                published_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_template_versions", x => x.id);
                table.ForeignKey(
                    name: "fk_template_versions_templates_template_id",
                    column: x => x.template_id,
                    principalTable: "templates",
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
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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

        migrationBuilder.CreateIndex(
            name: "ix_template_versions_template_id_number",
            table: "template_versions",
            columns: new[] { "template_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_template_versions_tenant_id_identity",
            table: "template_versions",
            columns: new[] { "tenant_id", "identity" });

        migrationBuilder.CreateIndex(
            name: "ix_templates_tenant_id_kind_name",
            table: "templates",
            columns: new[] { "tenant_id", "kind", "name" },
            unique: true);

        migrationBuilder.Sql("""
            ALTER TABLE templates ADD CONSTRAINT ck_templates_kind CHECK (kind IN ('ingestion','extraction','compilation','retrieval','ontology','profile'));
            ALTER TABLE templates ADD CONSTRAINT ck_templates_name CHECK (name ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$');
            ALTER TABLE templates ADD CONSTRAINT ck_templates_sharing CHECK (sharing IN ('private','tenant'));
            ALTER TABLE template_versions ADD CONSTRAINT ck_template_versions_number CHECK (number > 0);
            ALTER TABLE template_versions ADD CONSTRAINT ck_template_versions_state CHECK (state IN ('published','retired'));
            ALTER TABLE skills ADD CONSTRAINT ck_skills_name CHECK (name ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$');
            ALTER TABLE skills ADD CONSTRAINT ck_skills_sharing CHECK (sharing IN ('private','tenant'));
            ALTER TABLE skill_files ADD CONSTRAINT ck_skill_files_path CHECK (path !~ '(^|/)\.\.(/|$)' AND path !~ '^/');
            ALTER TABLE skill_files ADD CONSTRAINT ck_skill_files_role CHECK (role IN ('skill','resource','script'));

            CREATE FUNCTION refuse_template_version_update() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN
                 IF NEW.document IS DISTINCT FROM OLD.document OR NEW.identity IS DISTINCT FROM OLD.identity
                    OR NEW.source IS DISTINCT FROM OLD.source OR NEW.refs IS DISTINCT FROM OLD.refs
                    OR NEW.number IS DISTINCT FROM OLD.number OR NEW.template_id IS DISTINCT FROM OLD.template_id THEN
                    RAISE EXCEPTION 'a published template version is immutable' USING ERRCODE = 'restrict_violation';
                 END IF;
                 RETURN NEW;
               END $$;
            CREATE TRIGGER immutable BEFORE UPDATE ON template_versions FOR EACH ROW EXECUTE FUNCTION refuse_template_version_update();
            """);

        migrationBuilder.EnableTenantIsolation(
            "templates",
            "template_versions",
            "skills",
            "skill_versions",
            "skill_files");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "skill_files");

        migrationBuilder.DropTable(
            name: "template_versions");

        migrationBuilder.DropTable(
            name: "skill_versions");

        migrationBuilder.DropTable(
            name: "templates");

        migrationBuilder.DropTable(
            name: "skills");

        migrationBuilder.Sql("DROP FUNCTION IF EXISTS refuse_template_version_update();");
    }
}
