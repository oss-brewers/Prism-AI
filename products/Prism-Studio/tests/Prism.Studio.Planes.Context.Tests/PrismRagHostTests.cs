using System.Security.Cryptography;
using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T10.4, contract tier: the publication and activation of a context layer against Prism-RAG's own host (<see cref="PrismRagHost"/>), over HTTP
/// with a binding's shared key. Studio, as a builder of workspace acme, validates, stores a skill and a layer's templates, makes the dataset by name,
/// stores nothing twice when it repeats, previews and activates; Prism-RAG holds the pins Studio recorded. The templates the context compiler writes
/// pass Prism-RAG's validation.</summary>
[Collection(PrismRagHostCollection.Name)]
[Trait("Category", "Contract")]
public sealed class PrismRagHostTests(PrismRagHost host, PostgreSqlFixture postgres)
{
    private const string Real = "real";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] SkillMd = "---\nname: contracts\ndescription: Reads the parties and dates of a contract.\n---\nRead the parties and the dates of the contract.\n"u8.ToArray();

    private async Task<ContextRig> RigAsync()
    {
        if (host.Unavailable is { } why)
        {
            Assert.Skip(why);
        }

        var rig = await ContextRig.CreateAsync(postgres, o => o.AllowedEndpoints.Add(host.Address.ToString()));
        rig.Secrets.Values["acme/prism-rag-key"] = host.SharedKey;
        await rig.Bindings.AddAsync(ContextRig.Acme, new ContextBinding(Real, "Prism-RAG", ContextBindingMode.Http) { Endpoint = host.Address, CredentialSecret = "prism-rag-key" },
            "user:ada", Ct);
        return rig;
    }

    private static JsonElement Json(string text, string suffix) => JsonElement.Parse(text.Replace("SUFFIX", suffix, StringComparison.Ordinal).Replace("VERSION", new string('a', 64), StringComparison.Ordinal));

    private static ContextPlan Plan(string suffix) => new()
    {
        Binding = Real,
        Skills = [new SkillPackage("contracts", new string('a', 64)) { Files = [new SkillFile("SKILL.md", Convert.ToHexStringLower(SHA256.HashData(SkillMd)), "skill") { Content = SkillMd }] }],
        Templates =
        [
            new TemplateDocument("extraction", $"kb{suffix}-x", Json("""
                {"template":"prism.rag/1.0","kind":"extraction","name":"kbSUFFIX-x","scope":"document","skill":"contracts@sha256:VERSION",
                 "output":{"target":"metadata","schema":{"type":"object"}},"onInvalid":"repair-once"}
                """, suffix)),
            new TemplateDocument("ingestion", $"kb{suffix}-r", Json("""
                {"template":"prism.rag/1.0","kind":"ingestion","name":"kbSUFFIX-r",
                 "stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"token","chunkSize":512},"extract":["kbSUFFIX-x"],"embed":{"fields":["text"]},"index":{}}}
                """, suffix)),
            new TemplateDocument("retrieval", $"kb{suffix}-s", Json("""
                {"template":"prism.rag/1.0","kind":"retrieval","name":"kbSUFFIX-s","strategy":"hybrid","settings":{"topN":8},"answer":{"citations":{"markers":true}}}
                """, suffix)),
        ],
        Datasets = [new DatasetRequest($"handbook{suffix}")],
        Pins = [new DatasetPin($"handbook{suffix}") { Templates = [$"kb{suffix}-r"] }],
    };

    [Fact]
    public async Task A_layer_is_published_once_and_activated_in_prism_rags_own_host()
    {
        await using var rig = await RigAsync();
        var plane = rig.Plane;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var plan = Plan(suffix);

        (await plane.CheckBindingAsync(ContextRig.Ana, Real, Ct)).Reachable.Should().BeTrue(await host.LogsAsync());
        // Before anything is stored, the skill and the extraction are not in Prism-RAG: what the publication stores first is no error.
        var findings = await plane.ValidateTemplatesAsync(ContextRig.Ana, Real, plan.Templates, Ct);
        findings.Where(f => f.Severity == FindingSeverity.Error).Should().BeEmpty(string.Join("; ", findings.Select(f => $"{f.Code} {f.Pointer} {f.Arguments.GetValueOrDefault("message")}")));
        findings.Select(f => (f.Code, f.Severity)).Should().Contain([("TPL-402", FindingSeverity.Info), ("TPL-401", FindingSeverity.Info)]);

        ContextPublication published;
        try
        {
            published = await plane.PublishAsync(ContextRig.Ana, Real, plan, Ct);
        }
        catch (PlaneException exception)
        {
            throw new InvalidOperationException($"{exception.Error.Code}: {exception.Error.Message} {string.Join("; ", exception.Error.Fields.Select(f => f.Field + " " + f.Message))}\n{await host.LogsAsync()}", exception);
        }

        published.Templates.Select(t => t.Name).Should().Equal($"kb{suffix}-x", $"kb{suffix}-r", $"kb{suffix}-s");
        published.Templates.Should().OnlyContain(t => t.Identity.StartsWith("sha256:", StringComparison.Ordinal) && t.Identity.Length == 71);
        published.Skills["contracts"].Should().MatchRegex("^sha256:[0-9a-f]{64}$").And.NotContain(new string('a', 64), "Prism-RAG versions a skill by its own hash");
        var dataset = published.Datasets[$"handbook{suffix}"];
        published.Pins.Should().ContainSingle().Which.Should().Match<DatasetPin>(p => p.Dataset == dataset && p.Templates.Single() == published.Templates[1].Reference);

        // Repeated: the same identities, and the dataset found by its name.
        var again = await plane.PublishAsync(ContextRig.Ana, Real, plan, Ct);
        again.Templates.Should().Equal(published.Templates);
        again.Datasets.Should().Equal(published.Datasets);

        // The preview of re-ingesting every document of a new dataset, then the activation, which Prism-RAG holds as the pins Studio recorded.
        (await plane.PreviewActivationAsync(ContextRig.Ana, Real, published.Pins, Ct)).Should().ContainSingle().Which.Documents.Should().Be(0);
        var activated = await plane.ActivateAsync(ContextRig.Ana, Real, published.Pins, ReapplyMode.AllDocuments, Ct);
        activated.Should().ContainSingle().Which.Should().Match<DatasetActivation>(a => a.Dataset == dataset && a.Affected == 0 && a.Reingesting == 0);
        var pins = await plane.ForwardAsync(ContextRig.Ana, Real, new ForwardedRequest("GET", $"/rag/v1/datasets/{dataset}/templates"), Ct);
        pins.Status.Should().Be(200);
        await using (pins.Body)
        {
            var held = JsonDocument.Parse(pins.Body!).RootElement.GetProperty("pins");
            held.GetArrayLength().Should().Be(1);
            held[0].GetProperty("identity").GetString().Should().EndWith(published.Templates[1].Identity["sha256:".Length..], "Prism-RAG pins the version Studio recorded");
        }
    }

    [Fact]
    public async Task A_template_prism_rag_refuses_is_rejected_by_its_publication_with_its_findings()
    {
        await using var rig = await RigAsync();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var refused = new TemplateDocument("ingestion", $"kb{suffix}-bad", Json("""
            {"template":"prism.rag/1.0","kind":"ingestion","name":"kbSUFFIX-bad","stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"no-such-chunker"},"index":{}}}
            """, suffix));

        var publishing = async () => await rig.Plane.PublishAsync(ContextRig.Ana, Real, new ContextPlan { Binding = Real, Templates = [refused] }, Ct);

        var error = (await publishing.Should().ThrowAsync<PlaneException>()).Which.Error;
        error.Code.Should().Be(StudioErrors.ContextRejected, error.Message);
        error.Fields.Should().NotBeEmpty().And.OnlyContain(f => f.Field.StartsWith("/templates/0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_templates_the_context_compiler_writes_pass_prism_rags_validation()
    {
        await using var rig = await RigAsync();
        var document = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"context","settings":{"binding":"real"},"variables":{},
             "nodes":[{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},
                      {"id":"r1","type":"route","config":{"match":{"all":[{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}]}}},
                      {"id":"p","type":"parse","config":{"parser":"auto"}},{"id":"c","type":"chunk","config":{"chunker":"token","token":{"chunkSize":512}}},{"id":"e","type":"embed","config":{"fields":["text"]}},{"id":"i","type":"index"},
                      {"id":"r2","type":"route"},{"id":"p2","type":"parse","config":{"parser":"auto"}},{"id":"c2","type":"chunk","config":{"chunker":"token"}},{"id":"e2","type":"embed","config":{"fields":["text"]}},{"id":"i2","type":"index"},
                      {"id":"s","type":"strategy","config":{"strategy":"hybrid"}},{"id":"a","type":"answer-settings","config":{"citations":"inline"}}],
             "edges":[{"from":"ds","to":"r1"},{"from":"r1","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"e"},{"from":"e","to":"i"},
                      {"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"e2"},{"from":"e2","to":"i2"},{"from":"s","to":"a"}]}
            """).Document!;
        var templates = ContextCompiler.Draft(document, "kb").Plan.Templates;

        var findings = await rig.Plane.ValidateTemplatesAsync(ContextRig.Ana, Real, templates, Ct);

        templates.Select(t => t.Name).Should().Equal("kb-r1", "kb-r2", "kb-s");
        findings.Where(f => f.Severity == FindingSeverity.Error).Should().BeEmpty(string.Join("; ", findings.Select(f => $"{f.Code} {f.Pointer} {f.Arguments.GetValueOrDefault("message")}")));
    }
}

[CollectionDefinition(Name)]
public sealed class PrismRagHostCollection : ICollectionFixture<PrismRagHost>, ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "prism-rag-host";
}
