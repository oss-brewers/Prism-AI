using System.Text;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>The golden documents of <c>tests/fixtures/canvases</c> (T5.1): each is read, written back, and its canonical bytes and hash are
/// the committed ones. With <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c> the committed files are written again, for review.</summary>
public sealed class GoldenDocumentTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases");

    public static TheoryData<string> Names => [.. Directory.GetFiles(Folder, "*.json")
        .Select(Path.GetFileName)
        .Where(name => !name!.EndsWith(".canonical.json", StringComparison.Ordinal) && !name.EndsWith(".plan.json", StringComparison.Ordinal) && !name.EndsWith(".templates.json", StringComparison.Ordinal))
        .Select(name => name![..^".json".Length])
        .Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_golden_document_reads_writes_and_hashes_as_committed(string name)
    {
        var reading = CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, name + ".json")));
        reading.Problem.Should().BeNull();
        var bytes = CanvasWriter.CanonicalBytes(reading.Document!);
        var hash = CanvasWriter.Hash(reading.Document!);

        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            var source = SourceFolder();
            File.WriteAllBytes(Path.Combine(source, name + ".canonical.json"), bytes);
            File.WriteAllText(Path.Combine(source, name + ".sha256"), hash + "\n");
            return;
        }

        Encoding.UTF8.GetString(bytes).Should().Be(File.ReadAllText(Path.Combine(Folder, name + ".canonical.json")));
        hash.Should().Be(File.ReadAllText(Path.Combine(Folder, name + ".sha256")).Trim());
        CanvasWriter.Hash(reading.Json!).Should().Be(hash, "the JSON as sent hashes as the document it reads as");
        CanvasWriter.Hash(CanvasReader.Read(CanvasWriter.Text(reading.Document!)).Document!).Should().Be(hash, "a document written back hashes the same");
    }

    [Fact]
    public void There_are_at_least_three_golden_documents_of_each_kind()
    {
        var kinds = Names.Select(row => CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, row.Data + ".json"))).Document!.Kind).ToList();

        foreach (var kind in Enum.GetValues<CanvasKind>())
        {
            kinds.Count(k => k == kind).Should().BeGreaterThanOrEqualTo(3, $"the kind {kind} needs three golden documents");
        }
    }

    private static string SourceFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tests", "fixtures", "canvases")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "tests", "fixtures", "canvases");
    }
}
