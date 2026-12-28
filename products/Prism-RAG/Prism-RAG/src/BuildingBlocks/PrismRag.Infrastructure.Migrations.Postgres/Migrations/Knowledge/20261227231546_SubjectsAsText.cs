using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Knowledge;

/// <inheritdoc />
public partial class SubjectsAsText : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.2: owners and actors become subjects, in place, their data kept as the uuid's text, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_datasets_owner_name",
            table: "datasets");

        migrationBuilder.MoveUserToSubject("datasets", "owner_user_id", renameTo: "owner_subject");
        migrationBuilder.MoveUserToSubject("documents", "uploaded_by");
        migrationBuilder.MoveUserToSubject("files", "created_by");
        migrationBuilder.MoveUserToSubject("folders", "created_by");
        migrationBuilder.MoveUserToSubject("quarantined_uploads", "uploaded_by");
        migrationBuilder.MoveUserToSubject("upload_sessions", "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_datasets_owner_name",
            table: "datasets",
            columns: new[] { "tenant_id", "owner_subject", "name_key" },
            unique: true,
            filter: "deleted_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the user's uuid; a subject that is not a uuid's text fails, as it must.
        migrationBuilder.DropIndex(
            name: "ix_datasets_owner_name",
            table: "datasets");

        migrationBuilder.MoveSubjectBackToUser("upload_sessions", "created_by");
        migrationBuilder.MoveSubjectBackToUser("quarantined_uploads", "uploaded_by");
        migrationBuilder.MoveSubjectBackToUser("folders", "created_by");
        migrationBuilder.MoveSubjectBackToUser("files", "created_by");
        migrationBuilder.MoveSubjectBackToUser("documents", "uploaded_by");
        migrationBuilder.MoveSubjectBackToUser("datasets", "owner_user_id", renamedTo: "owner_subject");

        migrationBuilder.CreateIndex(
            name: "ix_datasets_owner_name",
            table: "datasets",
            columns: new[] { "tenant_id", "owner_user_id", "name_key" },
            unique: true,
            filter: "deleted_at IS NULL");
    }
}
