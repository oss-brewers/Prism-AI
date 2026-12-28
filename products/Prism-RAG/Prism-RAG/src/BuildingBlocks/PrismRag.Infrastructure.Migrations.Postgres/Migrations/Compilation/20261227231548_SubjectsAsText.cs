using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Compilation;

/// <inheritdoc />
public partial class SubjectsAsText : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.2: the owner becomes a subject, in place, its data kept as the uuid's text, rather than dropped and added.
        migrationBuilder.MoveUserToSubject("compilation_template_groups", "owner_user_id", renameTo: "owner_subject");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the user's uuid; a subject that is not a uuid's text fails, as it must.
        migrationBuilder.MoveSubjectBackToUser("compilation_template_groups", "owner_user_id", renamedTo: "owner_subject");
    }
}
