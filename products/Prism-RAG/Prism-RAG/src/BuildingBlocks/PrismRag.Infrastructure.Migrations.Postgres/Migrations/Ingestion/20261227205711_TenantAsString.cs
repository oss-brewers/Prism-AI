using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Ingestion;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_ingestion_runs_workspace_id_dataset_id_created_at",
            table: "ingestion_runs");

        migrationBuilder.DropIndex(
            name: "ix_ingestion_runs_workspace_id_status",
            table: "ingestion_runs");

        migrationBuilder.DropPrimaryKey(
            name: "pk_enrichment_cache",
            table: "enrichment_cache");

        migrationBuilder.DropIndex(
            name: "ix_enrichment_cache_workspace_id_dataset_id",
            table: "enrichment_cache");

        migrationBuilder.DropIndex(
            name: "ix_enrichment_cache_workspace_id_document_id",
            table: "enrichment_cache");

        migrationBuilder.DropPrimaryKey(
            name: "pk_embedding_cache",
            table: "embedding_cache");

        migrationBuilder.DropIndex(
            name: "ix_embedding_cache_workspace_id_dataset_id",
            table: "embedding_cache");

        migrationBuilder.DropIndex(
            name: "ix_embedding_cache_workspace_id_document_id",
            table: "embedding_cache");

        migrationBuilder.MoveToTenant();

        migrationBuilder.AddPrimaryKey(
            name: "pk_enrichment_cache",
            table: "enrichment_cache",
            columns: new[] { "tenant_id", "key" });

        migrationBuilder.AddPrimaryKey(
            name: "pk_embedding_cache",
            table: "embedding_cache",
            columns: new[] { "tenant_id", "model_key", "text_hash" });

        migrationBuilder.CreateIndex(
            name: "ix_ingestion_runs_tenant_id_dataset_id_created_at",
            table: "ingestion_runs",
            columns: new[] { "tenant_id", "dataset_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_ingestion_runs_tenant_id_status",
            table: "ingestion_runs",
            columns: new[] { "tenant_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_enrichment_cache_tenant_id_dataset_id",
            table: "enrichment_cache",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.CreateIndex(
            name: "ix_enrichment_cache_tenant_id_document_id",
            table: "enrichment_cache",
            columns: new[] { "tenant_id", "document_id" });

        migrationBuilder.CreateIndex(
            name: "ix_embedding_cache_tenant_id_dataset_id",
            table: "embedding_cache",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.CreateIndex(
            name: "ix_embedding_cache_tenant_id_document_id",
            table: "embedding_cache",
            columns: new[] { "tenant_id", "document_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("ingestion_runs", renamed: true);
        migrationBuilder.MoveBackFromTenant("ingestion_stage_runs", renamed: true);
        migrationBuilder.MoveBackFromTenant("embedding_cache", renamed: true);
        migrationBuilder.MoveBackFromTenant("ingestion_messages", renamed: true);
        migrationBuilder.MoveBackFromTenant("search_operations", renamed: true);
        migrationBuilder.MoveBackFromTenant("enrichment_cache", renamed: true);
    }
}
