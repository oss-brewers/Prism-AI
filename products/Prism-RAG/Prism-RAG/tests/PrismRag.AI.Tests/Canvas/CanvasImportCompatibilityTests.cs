using System.Text.Json;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// The fixtures of the compatibility policy (WP-9.12), kept under <c>tests/fixtures</c>: an export of every canvas schema
/// version and every checkpoint envelope version a release still reads. A release that adds a version adds its folder;
/// one that stops reading a version moves its fixtures to <c>unsupported</c>, where they must be refused.
/// </summary>
internal static class CompatibilityFixtures
{
    public static string Folder(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine([folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found."), "tests", "fixtures", .. parts]);
    }

    public static IEnumerable<string> Versions(string family) =>
        Directory.EnumerateDirectories(Folder(family)).Select(Path.GetFileName).OfType<string>()
            .Where(name => name is not ("unsupported" or "expected"))
            .Order(StringComparer.Ordinal);
}

/// <summary>
/// NFR-COMP-002 (WP-9.12): every canvas schema version a release reads has exported agent and pipeline documents under
/// <c>tests/fixtures/canvas/&lt;version&gt;</c>, and each imports, upgraded to the current version, into the canonical document
/// recorded under <c>expected</c>; a version no release reads any more is refused with the versions it does read. With
/// <c>PRISMRAG_UPDATE_FIXTURES=1</c> the test writes the expected documents instead of comparing them, for a release that
/// adds an upgrader on purpose.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CanvasImportCompatibilityTests
{
    public static TheoryData<string, string> Fixtures()
    {
        var data = new TheoryData<string, string>();
        foreach (var version in CompatibilityFixtures.Versions("canvas"))
        {
            foreach (var file in Directory.EnumerateFiles(CompatibilityFixtures.Folder("canvas", version), "*.json").Order(StringComparer.Ordinal))
            {
                data.Add(version, Path.GetFileName(file));
            }
        }

        return data;
    }

    [Fact]
    public void Every_supported_schema_version__has_an_agent_and_a_pipeline_export__and_every_folder_is_a_supported_version()
    {
        var folders = CompatibilityFixtures.Versions("canvas").ToList();

        folders.Should().BeEquivalentTo(CanvasUpgrader.SupportedVersions, "each version a release reads has fixtures, and fixtures of a version it no longer reads move to unsupported");
        foreach (var version in folders)
        {
            var files = Directory.EnumerateFiles(CompatibilityFixtures.Folder("canvas", version), "*.json").Select(Path.GetFileName).ToList();
            files.Should().Contain(file => file!.StartsWith("agent-", StringComparison.Ordinal), "version {0} has an agent export", version);
            files.Should().Contain(file => file!.StartsWith("pipeline-", StringComparison.Ordinal), "version {0} has a pipeline export", version);
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void An_export_of_a_supported_version__imports_into_the_current_schema__as_recorded(string version, string file)
    {
        var json = File.ReadAllText(CompatibilityFixtures.Folder("canvas", version, file));
        JsonDocument.Parse(json).RootElement.GetProperty("schemaVersion").GetString().Should().Be(version, "a fixture sits in the folder of its version");

        var document = CanvasSerializer.Deserialize(json);
        var canonical = CanvasSerializer.Serialize(document);

        document.SchemaVersion.Should().Be(CanvasDocument.CurrentSchemaVersion);
        document.Kind.Should().Be(file.StartsWith("pipeline-", StringComparison.Ordinal) ? CanvasKind.Pipeline : CanvasKind.Agent);
        CanvasSerializer.Serialize(CanvasSerializer.Deserialize(canonical)).Should().Be(canonical, "the imported document writes and reads back the same");
        var expected = CompatibilityFixtures.Folder("canvas", "expected", $"{version}-{file}");
        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            File.WriteAllText(expected, canonical + "\n");
        }

        File.Exists(expected).Should().BeTrue($"{expected} records what the export imports as; run this test with PRISMRAG_UPDATE_FIXTURES=1 to write it");
        File.ReadAllText(expected).TrimEnd('\n').Should().Be(canonical, "an export imports as it did when its version was current, unless a release changed the upgrade on purpose");
    }

    [Fact]
    public void An_export_of_a_version_no_release_reads__is_refused_with_the_versions_it_does_read()
    {
        var files = Directory.EnumerateFiles(CompatibilityFixtures.Folder("canvas", "unsupported"), "*.json").ToList();

        files.Should().NotBeEmpty();
        foreach (var file in files)
        {
            var act = () => CanvasSerializer.Deserialize(File.ReadAllText(file));

            act.Should().Throw<CanvasFormatException>().WithMessage($"*which this release cannot read. It reads {string.Join(", ", CanvasUpgrader.SupportedVersions)}.");
        }
    }
}

/// <summary>
/// NFR-COMP-003 (WP-9.12): every checkpoint envelope version in the range a release reads, from
/// <see cref="CheckpointEnvelopeMigrator.OldestVersion"/> to <see cref="CheckpointEnvelopeMigrator.CurrentVersion"/>, has a
/// stored checkpoint under <c>tests/fixtures/checkpoints/v&lt;n&gt;</c> that reads and opens to its payload, so that a run
/// suspended by an earlier release of the major version resumes; one outside the range is refused with its code.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CheckpointEnvelopeCompatibilityTests
{
    private static IEnumerable<int> Range => Enumerable.Range(CheckpointEnvelopeMigrator.OldestVersion, CheckpointEnvelopeMigrator.CurrentVersion - CheckpointEnvelopeMigrator.OldestVersion + 1);

    public static TheoryData<int> SupportedVersions() => [.. Range];

    [Fact]
    public void The_fixtures__are_the_supported_range__no_more_and_no_less()
    {
        CompatibilityFixtures.Versions("checkpoints").Should().BeEquivalentTo(Range.Select(version => $"v{version}"));
    }

    [Theory]
    [MemberData(nameof(SupportedVersions))]
    public void A_checkpoint_of_a_supported_envelope_version__reads_and_opens_to_its_payload(int version)
    {
        var folder = CompatibilityFixtures.Folder("checkpoints", $"v{version}");
        var payload = File.ReadAllBytes(Path.Combine(folder, "payload.json"));

        var envelope = CheckpointEnvelopeMigrator.Read(File.ReadAllText(Path.Combine(folder, "envelope.json")), $"fixture-v{version}");
        var opened = CheckpointEnvelopeMigrator.Open(envelope, payload, $"fixture-v{version}");

        envelope.Version.Should().Be(CheckpointEnvelopeMigrator.CurrentVersion, "an envelope is read in the current form");
        envelope.Format.Should().Be(CheckpointEnvelopeMigrator.JsonFormat);
        opened.Should().Equal(payload);
        (envelope.PayloadSha256 is null).Should().Be(version == 1, "only version 1 has no hash to check");
    }

    [Fact]
    public void A_checkpoint_outside_the_range__is_refused_as_unsupported()
    {
        foreach (var file in Directory.EnumerateFiles(CompatibilityFixtures.Folder("checkpoints", "unsupported"), "*.json"))
        {
            var act = () => CheckpointEnvelopeMigrator.Read(File.ReadAllText(file), Path.GetFileName(file));

            act.Should().Throw<CheckpointFormatException>().Which.Code.Should().Be(CheckpointFormatException.UnsupportedCode);
        }
    }
}
