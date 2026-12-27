using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Knowledge;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_quarantined_uploads_workspace_id_quarantined_at",
            table: "quarantined_uploads");

        migrationBuilder.DropIndex(
            name: "ix_folders_workspace_id_parent_id_name_key",
            table: "folders");

        migrationBuilder.DropIndex(
            name: "ix_files_workspace_id_folder_id_name_key",
            table: "files");

        migrationBuilder.DropIndex(
            name: "ix_datasets_owner_name",
            table: "datasets");

        migrationBuilder.DropIndex(
            name: "ix_datasets_workspace_id_deleted_at",
            table: "datasets");

        migrationBuilder.DropIndex(
            name: "ix_blobs_workspace_id_sha256",
            table: "blobs");

        migrationBuilder.MoveToTenant();

        migrationBuilder.CreateIndex(
            name: "ix_quarantined_uploads_tenant_id_quarantined_at",
            table: "quarantined_uploads",
            columns: new[] { "tenant_id", "quarantined_at" });

        migrationBuilder.CreateIndex(
            name: "ix_folders_tenant_id_parent_id_name_key",
            table: "folders",
            columns: new[] { "tenant_id", "parent_id", "name_key" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_files_tenant_id_folder_id_name_key",
            table: "files",
            columns: new[] { "tenant_id", "folder_id", "name_key" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_datasets_owner_name",
            table: "datasets",
            columns: new[] { "tenant_id", "owner_user_id", "name_key" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_datasets_tenant_id_deleted_at",
            table: "datasets",
            columns: new[] { "tenant_id", "deleted_at" });

        migrationBuilder.CreateIndex(
            name: "ix_blobs_tenant_id_sha256",
            table: "blobs",
            columns: new[] { "tenant_id", "sha256" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("upload_sessions", renamed: true);
        migrationBuilder.MoveBackFromTenant("blobs", renamed: true);
        migrationBuilder.MoveBackFromTenant("chunk_overrides", renamed: true);
        migrationBuilder.MoveBackFromTenant("datasets", renamed: true);
        migrationBuilder.MoveBackFromTenant("dataset_rows", renamed: true);
        migrationBuilder.MoveBackFromTenant("documents", renamed: true);
        migrationBuilder.MoveBackFromTenant("document_generations", renamed: true);
        migrationBuilder.MoveBackFromTenant("folders", renamed: true);
        migrationBuilder.MoveBackFromTenant("quarantined_uploads", renamed: true);
        migrationBuilder.MoveBackFromTenant("files", renamed: true);
        migrationBuilder.MoveBackFromTenant("dataset_templates", renamed: false);
    }
}
