using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Access;

/// <inheritdoc />
public partial class SubjectsAsText : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.2: the user's id becomes the subject, in place, its data kept as the uuid's text, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_api_keys_tenant_id_user_id",
            table: "api_keys");

        migrationBuilder.DropIndex(
            name: "ix_api_keys_user_id",
            table: "api_keys");

        migrationBuilder.MoveUserToSubject("api_keys", "user_id", renameTo: "created_by");
        migrationBuilder.MoveUserToSubject("grants", "principal_id");
        migrationBuilder.MoveUserToSubject("grants", "granted_by");

        // Keys of the form prk_ have a prefix of 12 characters; those made before keep theirs of 8.
        migrationBuilder.AlterColumn<string>(
            name: "prefix",
            table: "api_keys",
            type: "character varying(12)",
            maxLength: 12,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(8)",
            oldMaxLength: 8);

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_created_by",
            table: "api_keys",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_tenant_id_created_by",
            table: "api_keys",
            columns: new[] { "tenant_id", "created_by" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the user's uuid; a subject that is not a uuid's text, or a key of the prk_ form, fails, as it must.
        migrationBuilder.DropIndex(
            name: "ix_api_keys_created_by",
            table: "api_keys");

        migrationBuilder.DropIndex(
            name: "ix_api_keys_tenant_id_created_by",
            table: "api_keys");

        migrationBuilder.AlterColumn<string>(
            name: "prefix",
            table: "api_keys",
            type: "character varying(8)",
            maxLength: 8,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(12)",
            oldMaxLength: 12);

        migrationBuilder.MoveSubjectBackToUser("grants", "granted_by");
        migrationBuilder.MoveSubjectBackToUser("grants", "principal_id");
        migrationBuilder.MoveSubjectBackToUser("api_keys", "user_id", renamedTo: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_tenant_id_user_id",
            table: "api_keys",
            columns: new[] { "tenant_id", "user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_user_id",
            table: "api_keys",
            column: "user_id");
    }
}
