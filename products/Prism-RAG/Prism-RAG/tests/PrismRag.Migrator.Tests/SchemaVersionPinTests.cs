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
        // The baseline of C7.1 replaced every migration before it; schema_info starts again at 1.0.
        ("1.0", "20261228090537_Baseline"),
    ];

    // Migrations whose versions were raised and whose files are gone: none since the baseline.
    private static readonly string[] _withdrawn = [];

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
