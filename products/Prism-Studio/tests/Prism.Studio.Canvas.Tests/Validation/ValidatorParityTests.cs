using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>ValidatorParity (L03, section 3.3): the server's findings for passes 1 to 4 over the golden documents of <c>tests/fixtures/canvas</c>
/// are the expected ones, code for code and pointer for pointer, in order; the client's <c>ValidatorParity.test.ts</c> reads the same files.</summary>
public sealed class ValidatorParityTests
{
    internal static readonly string Folder = Source("tests", "fixtures", "canvas");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>The client's catalogue fixture, every kind's descriptors together.</summary>
    internal static NodeCatalogue Catalogue { get; } = new(
        JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "catalogue.json")))!["kinds"]!.AsObject()
            .SelectMany(kind => kind.Value!.AsArray().Select(d => d.Deserialize<NodeDescriptor>(Options)!)));

    public static TheoryData<string> Golden => [.. Directory.GetFiles(Path.Combine(Folder, "golden"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Golden))]
    public void A_golden_document_gives_its_expected_findings(string name)
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "golden", name + ".json")))!;
        var capabilities = golden["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var context = new ValidationContext { Nodes = Catalogue, Capabilities = capabilities };

        var report = new CanvasValidator().Validate(golden["document"], context, ValidationPasses.ClientSide);

        var expected = golden["expected"]!.AsArray().Select(e => (e!["code"]!.GetValue<string>(), e["nodeId"]?.GetValue<string>(), e["pointer"]?.GetValue<string>() ?? string.Empty)).ToList();
        report.Findings.Select(f => (f.Code, f.NodeId, f.Pointer)).Should().Equal(expected);
    }

    [Fact]
    public void There_are_golden_documents_of_every_kind()
    {
        var kinds = Golden.Select(row => JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "golden", row.Data + ".json")))!["document"]!["kind"]!.GetValue<string>()).ToHashSet();

        kinds.Should().BeEquivalentTo(["agent", "team", "flow", "context"]);
    }

    internal static string Source(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine([directory.FullName, .. parts])))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory!.FullName, .. parts]);
    }
}
