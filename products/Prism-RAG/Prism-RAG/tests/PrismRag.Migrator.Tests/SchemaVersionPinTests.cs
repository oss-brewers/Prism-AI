using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// The relational schema's version is raised with every release that adds a migration, or the schema guard cannot tell a
/// database migrated by an older build from one migrated by this one (D-R1-04).
/// </summary>
[Trait("Category", "Unit")]
public sealed class SchemaVersionPinTests
{
    /// <summary>
    /// Each version and the newest migration it was raised for, oldest first. A migration added after the last one listed
    /// fails the test until <see cref="RelationalSchema.Current"/> is raised and a row is added here.
    /// </summary>
    private static readonly (string Version, string NewestMigration)[] _raised =
    [
        ("1.17", "20261207125525_DocumentAccess"),
        ("1.18", "20261211160206_HostKeyRing"),
        ("1.19", "20261226182857_StageKeys"),
        ("1.20", "20261226230000_DropModelsTables"),
        ("1.21", "20261227090000_DropPipelines"),
        ("1.22", "20261227100000_JobIds"),
        ("1.23", "20261227120000_AccessTakesOver"),
        ("1.24", "20261227130000_TenantsAndAuditOutbox"),
        ("1.25", "20261227140000_TenantLimits"),
        ("1.26", "20261227150000_TemplateStore"),
        ("1.27", "20261227160000_DatasetTemplatePins"),
        ("1.28", "20261227170000_SkillLibrary"),
        ("1.29", "20261227185148_EvaluationByStrategy"),
        ("2.0", "20261227205729_TenantAsString"),
        ("3.0", "20261227231552_SubjectsAsText"),
        ("3.1", "20261228002535_MemoryEndUserIndex"),
    ];

    // Migrations of modules that left Prism-RAG (C3.4): their versions were raised, and their files are gone.
    private static readonly string[] _withdrawn = ["20261211160206_HostKeyRing"];

    [Fact]
    public void Current__newest_migration__is_the_one_the_current_version_was_raised_for()
    {
        var newest = Migrations().Max(StringComparer.Ordinal);

        newest.Should().Be(_raised[^1].NewestMigration, "a release that adds a migration raises RelationalSchema.Current and records its newest migration in this test");
        RelationalSchema.Current.Should().Be(SchemaVersion.Parse(_raised[^1].Version));
    }

    [Fact]
    public void Raised__versions__go_up_one_minor_step_at_a_time__or_one_major_step_for_a_change_that_is_not_only_additions()
    {
        for (var index = 1; index < _raised.Length; index++)
        {
            var previous = SchemaVersion.Parse(_raised[index - 1].Version);
            SchemaVersion.Parse(_raised[index].Version).Should().BeOneOf(new SchemaVersion(previous.Major, previous.Minor + 1), new SchemaVersion(previous.Major + 1, 0));
            string.CompareOrdinal(_raised[index].NewestMigration, _raised[index - 1].NewestMigration).Should().BePositive();
        }

        Migrations().Should().Contain(_raised.Select(row => row.NewestMigration).Except(_withdrawn));
    }

    private static List<string> Migrations()
    {
        var migrations = new List<string>();
        foreach (var target in MigrationTargets.All("Host=localhost;Database=never_opened").Where(target => target.CreateContext is not null))
        {
            using var context = target.CreateContext!();
            migrations.AddRange(context.Database.GetMigrations());
        }

        return migrations;
    }
}
