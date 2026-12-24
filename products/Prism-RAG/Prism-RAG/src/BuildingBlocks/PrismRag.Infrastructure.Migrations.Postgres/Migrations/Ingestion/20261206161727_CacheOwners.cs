using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Ingestion
{
    /// <inheritdoc />
    public partial class CacheOwners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "dataset_id",
                table: "enrichment_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                table: "enrichment_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "dataset_id",
                table: "embedding_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                table: "embedding_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_enrichment_cache_workspace_id_dataset_id",
                table: "enrichment_cache",
                columns: new[] { "workspace_id", "dataset_id" });

            migrationBuilder.CreateIndex(
                name: "ix_enrichment_cache_workspace_id_document_id",
                table: "enrichment_cache",
                columns: new[] { "workspace_id", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_embedding_cache_workspace_id_dataset_id",
                table: "embedding_cache",
                columns: new[] { "workspace_id", "dataset_id" });

            migrationBuilder.CreateIndex(
                name: "ix_embedding_cache_workspace_id_document_id",
                table: "embedding_cache",
                columns: new[] { "workspace_id", "document_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_enrichment_cache_workspace_id_dataset_id",
                table: "enrichment_cache");

            migrationBuilder.DropIndex(
                name: "ix_enrichment_cache_workspace_id_document_id",
                table: "enrichment_cache");

            migrationBuilder.DropIndex(
                name: "ix_embedding_cache_workspace_id_dataset_id",
                table: "embedding_cache");

            migrationBuilder.DropIndex(
                name: "ix_embedding_cache_workspace_id_document_id",
                table: "embedding_cache");

            migrationBuilder.DropColumn(
                name: "dataset_id",
                table: "enrichment_cache");

            migrationBuilder.DropColumn(
                name: "document_id",
                table: "enrichment_cache");

            migrationBuilder.DropColumn(
                name: "dataset_id",
                table: "embedding_cache");

            migrationBuilder.DropColumn(
                name: "document_id",
                table: "embedding_cache");
        }
    }
}
