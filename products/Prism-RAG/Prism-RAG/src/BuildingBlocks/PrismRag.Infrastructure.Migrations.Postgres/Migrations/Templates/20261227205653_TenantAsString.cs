using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Templates;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.MoveToTenant();
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("templates", renamed: false);
        migrationBuilder.MoveBackFromTenant("template_versions", renamed: false);
        migrationBuilder.MoveBackFromTenant("skill_files", renamed: false);
        migrationBuilder.MoveBackFromTenant("skills", renamed: false);
        migrationBuilder.MoveBackFromTenant("skill_versions", renamed: false);
    }
}
