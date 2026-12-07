using System.Text.Json.Nodes;
using PrismRag.Migration.Export;
using PrismRag.Migration.Planning;

namespace PrismRag.Migration.Tests;

/// <summary>
/// The synthetic fixture export (Fixtures/export): two tenants, four users of whom one is deleted, models of a provider
/// the mapping does not know, three live datasets with their files in the object storage folders, a dialog and three
/// graphs. It was written for these tests and holds no data of a real deployment.
/// </summary>
internal static class TestExports
{
    /// <summary>The options the fixture is imported with: its provider mapped to the scripted one, with that provider's key.</summary>
    public const string FixtureFactory = "FixtureAI";

    /// <summary>The fixture export's folder beside the tests.</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Fixtures", "export");

    /// <summary>The fixture export as the reader reads it.</summary>
    public static SourceExport Read() => ExportReader.Read(Folder);

    /// <summary>Options that map the fixture's provider to the scripted provider of the test hosts.</summary>
    public static ImportOptions ScriptedOptions(string? key = null) => new()
    {
        Providers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [FixtureFactory] = "scripted" },
        Credentials = key is null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [FixtureFactory] = key },
    };

    /// <summary>A copy of the fixture export in a new folder, for a run that writes its ledger and report beside it.</summary>
    public static DirectoryInfo Copy()
    {
        var target = Directory.CreateTempSubdirectory("prismrag-migration-");
        foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target.FullName, Path.GetRelativePath(Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        return target;
    }

    /// <summary>A dataset of the source with the given template and settings.</summary>
    public static SourceDataset Dataset(string template, string settings, string? language = "English", int priority = 0) => new(
        "kb-test",
        "tenant-test",
        "Test dataset",
        null,
        language,
        "team",
        null,
        template,
        (JsonObject)JsonNode.Parse(settings)!,
        0.2,
        0.3,
        priority,
        "user-test");
}
