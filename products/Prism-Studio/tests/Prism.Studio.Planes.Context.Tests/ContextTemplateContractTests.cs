using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>The contract half of the golden context canvases (T10.3): each template committed beside them (<c>tests/fixtures/canvases/context-*.templates.json</c>)
/// and each of Prism-RAG's built-in templates passes validation through the plane, on both bindings. The recorded host answers a template by the rules of
/// its format that need no catalogue (<see cref="RecordedRagHost.FormatFindings"/>), not by Prism-RAG's own validation: that waits for Prism-RAG's host in
/// a container, as the rest of the contract suite does.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Contract")]
public sealed class ContextTemplateContractTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Source(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine([directory.FullName, .. parts])))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory!.FullName, .. parts]);
    }

    private static TemplateDocument Template(JsonNode body) => new((string)body["kind"]!, (string)body["name"]!, JsonElement.Parse(body.ToJsonString()));

    private static List<TemplateDocument> Committed()
    {
        var canvases = Directory.GetFiles(Source("tests", "fixtures", "canvases"), "context-*.templates.json")
            .SelectMany(f => JsonNode.Parse(File.ReadAllText(f))!.AsArray().Select(t => Template(t!)));
        var builtin = Directory.GetFiles(Source("tests", "fixtures", "context", "builtin"), "*.json").Select(f => Template(JsonNode.Parse(File.ReadAllText(f))!));
        return [.. canvases, .. builtin];
    }

    public static TheoryData<string> Bindings => [ContextRig.Remote, ContextRig.Local];

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task Each_committed_template_passes_validation_through_the_plane(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var templates = Committed();
        templates.Count.Should().BeGreaterThan(30, "the three golden layers' templates and Prism-RAG's 28");

        var findings = await rig.Plane.ValidateTemplatesAsync(ContextRig.Ana, binding, templates, Ct);

        findings.Should().BeEmpty(string.Join("; ", findings.Select(f => $"{f.Arguments.GetValueOrDefault("template")} {f.Pointer} {f.Arguments.GetValueOrDefault("message")}")));
    }

    [Fact]
    public async Task A_template_its_format_refuses_is_answered_for_itself()
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        TemplateDocument[] broken =
        [
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","name":"a","match":[],"stages":{"parse":[],"compile":{},"transcribe":{}}}""")!),
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"extraction","name":"","scope":"page"}""")!),
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"compilation","name":"c"}""")!),
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"retrieval","name":"r"}""")!),
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"pipeline","name":"p"}""")!),
            Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","name":"s"}""")!),
        ];

        var findings = await rig.Plane.ValidateTemplatesAsync(ContextRig.Ana, ContextRig.Remote, broken, Ct);

        findings.Select(f => f.Pointer).Should().Equal(
            "/templates/0/match", "/templates/0/stages/parse", "/templates/0/stages/compile", "/templates/0/stages/transcribe",
            "/templates/1/name", "/templates/1/skill", "/templates/1/scope", "/templates/2/compilers", "/templates/3/strategy", "/templates/4/kind", "/templates/5/stages");
        findings.Should().AllSatisfy(f => f.Code.Should().Be("TPL-100"));
    }
}
