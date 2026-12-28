using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Knowledge;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "blobs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                media_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                storage_key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                ref_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                unreferenced_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_blobs", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "datasets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                owner_subject = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                language = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: false),
                sharing = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                embedding_model = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                embedding_dimensions = table.Column<int>(type: "integer", nullable: false),
                priority = table.Column<int>(type: "integer", nullable: false),
                settings = table.Column<string>(type: "jsonb", nullable: false),
                stats = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                is_tag_source = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_datasets", x => x.id);
                table.CheckConstraint("ck_datasets_sharing", "sharing IN ('private', 'tenant')");
            });

        migrationBuilder.CreateTable(
            name: "folders",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                name_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                path = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_folders", x => x.id);
                table.ForeignKey(
                    name: "fk_folders_folders_parent_id",
                    column: x => x.parent_id,
                    principalTable: "folders",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "quarantined_uploads",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                media_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                threat = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                scanner = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                uploaded_by = table.Column<string>(type: "text", nullable: true),
                storage_key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                quarantined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quarantined_uploads", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "dataset_templates",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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

        migrationBuilder.CreateTable(
            name: "upload_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                parts = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_upload_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_upload_sessions_datasets_dataset_id",
                    column: x => x.dataset_id,
                    principalTable: "datasets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "files",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                folder_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                name_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                blob_id = table.Column<Guid>(type: "uuid", nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                media_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                source_url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_files", x => x.id);
                table.ForeignKey(
                    name: "fk_files_blobs_blob_id",
                    column: x => x.blob_id,
                    principalTable: "blobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_files_folders_folder_id",
                    column: x => x.folder_id,
                    principalTable: "folders",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "documents",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                blob_id = table.Column<Guid>(type: "uuid", nullable: false),
                file_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                media_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                active_generation = table.Column<int>(type: "integer", nullable: false),
                indexing_generation = table.Column<int>(type: "integer", nullable: true),
                stats = table.Column<string>(type: "jsonb", nullable: false),
                uploaded_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                thumbnail_blob = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                overrides = table.Column<string>(type: "jsonb", nullable: true),
                template_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                metadata = table.Column<string>(type: "jsonb", nullable: false),
                source_url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                access = table.Column<string>(type: "jsonb", nullable: true),
                access_principals = table.Column<string[]>(type: "text[]", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_documents", x => x.id);
                table.CheckConstraint("ck_documents_status", "status IN ('pending', 'queued', 'running', 'succeeded', 'failed', 'cancelled')");
                table.ForeignKey(
                    name: "fk_documents_blobs_blob_id",
                    column: x => x.blob_id,
                    principalTable: "blobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_datasets_dataset_id",
                    column: x => x.dataset_id,
                    principalTable: "datasets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_files_file_id",
                    column: x => x.file_id,
                    principalTable: "files",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "chunk_overrides",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                generation = table.Column<int>(type: "integer", nullable: false),
                chunk_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                patch = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_chunk_overrides", x => x.id);
                table.ForeignKey(
                    name: "fk_chunk_overrides_documents_document_id",
                    column: x => x.document_id,
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "dataset_rows",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                generation = table.Column<int>(type: "integer", nullable: false),
                row_index = table.Column<int>(type: "integer", nullable: false),
                fields = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dataset_rows", x => x.id);
                table.ForeignKey(
                    name: "fk_dataset_rows_documents_document_id",
                    column: x => x.document_id,
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "document_generations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                generation = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                config_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                chunk_count = table.Column<int>(type: "integer", nullable: false),
                stage_results = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_generations", x => x.id);
                table.CheckConstraint("ck_document_generations_state", "state IN ('building', 'active', 'retiring', 'removed')");
                table.ForeignKey(
                    name: "fk_document_generations_documents_document_id",
                    column: x => x.document_id,
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_blobs_tenant_id_sha256",
            table: "blobs",
            columns: new[] { "tenant_id", "sha256" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_blobs_unreferenced_since",
            table: "blobs",
            column: "unreferenced_since",
            filter: "ref_count = 0");

        migrationBuilder.CreateIndex(
            name: "ix_chunk_overrides_document_id_chunk_id_kind",
            table: "chunk_overrides",
            columns: new[] { "document_id", "chunk_id", "kind" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_dataset_rows_dataset_id",
            table: "dataset_rows",
            column: "dataset_id");

        migrationBuilder.CreateIndex(
            name: "ix_dataset_rows_document_id_generation_row_index",
            table: "dataset_rows",
            columns: new[] { "document_id", "generation", "row_index" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_dataset_templates_dataset_id_position",
            table: "dataset_templates",
            columns: new[] { "dataset_id", "position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_datasets_owner_name",
            table: "datasets",
            columns: new[] { "tenant_id", "owner_subject", "name_key" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_datasets_tenant_id_deleted_at",
            table: "datasets",
            columns: new[] { "tenant_id", "deleted_at" });

        migrationBuilder.CreateIndex(
            name: "ix_document_generations_document_id_generation",
            table: "document_generations",
            columns: new[] { "document_id", "generation" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_documents_blob_id",
            table: "documents",
            column: "blob_id");

        migrationBuilder.CreateIndex(
            name: "ix_documents_dataset_id_created_at",
            table: "documents",
            columns: new[] { "dataset_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_documents_file_id",
            table: "documents",
            column: "file_id");

        migrationBuilder.CreateIndex(
            name: "ix_documents_transition_set",
            table: "documents",
            column: "dataset_id",
            filter: "indexing_generation IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_files_blob_id",
            table: "files",
            column: "blob_id");

        migrationBuilder.CreateIndex(
            name: "ix_files_folder_id",
            table: "files",
            column: "folder_id");

        migrationBuilder.CreateIndex(
            name: "ix_files_tenant_id_folder_id_name_key",
            table: "files",
            columns: new[] { "tenant_id", "folder_id", "name_key" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_folders_parent_id",
            table: "folders",
            column: "parent_id");

        migrationBuilder.CreateIndex(
            name: "ix_folders_path",
            table: "folders",
            column: "path");

        migrationBuilder.CreateIndex(
            name: "ix_folders_tenant_id_parent_id_name_key",
            table: "folders",
            columns: new[] { "tenant_id", "parent_id", "name_key" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_quarantined_uploads_tenant_id_quarantined_at",
            table: "quarantined_uploads",
            columns: new[] { "tenant_id", "quarantined_at" });

        migrationBuilder.CreateIndex(
            name: "ix_upload_sessions_dataset_id",
            table: "upload_sessions",
            column: "dataset_id");

        migrationBuilder.CreateIndex(
            name: "ix_upload_sessions_expires_at",
            table: "upload_sessions",
            column: "expires_at");

        migrationBuilder.EnableTenantIsolation(
            "blobs",
            "chunk_overrides",
            "dataset_rows",
            "dataset_templates",
            "datasets",
            "document_generations",
            "documents",
            "files",
            "folders",
            "quarantined_uploads",
            "upload_sessions");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "chunk_overrides");

        migrationBuilder.DropTable(
            name: "dataset_rows");

        migrationBuilder.DropTable(
            name: "dataset_templates");

        migrationBuilder.DropTable(
            name: "document_generations");

        migrationBuilder.DropTable(
            name: "quarantined_uploads");

        migrationBuilder.DropTable(
            name: "upload_sessions");

        migrationBuilder.DropTable(
            name: "documents");

        migrationBuilder.DropTable(
            name: "datasets");

        migrationBuilder.DropTable(
            name: "files");

        migrationBuilder.DropTable(
            name: "blobs");

        migrationBuilder.DropTable(
            name: "folders");
    }
}
