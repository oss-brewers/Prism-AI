using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform;

/// <inheritdoc />
public partial class SubjectsAsText : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.2: the actors become subjects, in place, their data kept as the uuid's text.
        migrationBuilder.MoveUserToSubject("operations", "created_by");
        migrationBuilder.MoveUserToSubject("webhook_subscriptions", "created_by");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the user's uuid; a subject that is not a uuid's text fails, as it must.
        migrationBuilder.MoveSubjectBackToUser("webhook_subscriptions", "created_by");
        migrationBuilder.MoveSubjectBackToUser("operations", "created_by");
    }
}
