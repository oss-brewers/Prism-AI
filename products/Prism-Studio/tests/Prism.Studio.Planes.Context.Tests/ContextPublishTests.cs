using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T10.4: the context plane's publication of a layer (L06, section 7.1), on both bindings, against the recorded Prism-RAG host. Skills are put
/// with their files and the templates that name them rewritten to the version Prism-RAG stored; templates are published in the plan's order; datasets,
/// memories and sources are made by name once; the pins come back by identity; a refusal is <c>studio.context.rejected</c> with Prism-RAG's findings
/// by template; a template that names another of the layer is validated as a draft.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Contract")]
public sealed class ContextPublishTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Bindings => [ContextRig.Remote, ContextRig.Local];

    private static readonly byte[] SkillMd = "---\nname: contracts\ndescription: Reads contracts.\n---\nRead the parties and the dates.\n"u8.ToArray();

    private static ContextPlan Plan(string studioVersion) => new()
    {
        Binding = "main",
        Skills = [new SkillPackage("contracts", studioVersion) { Files = [new SkillFile("SKILL.md", Convert.ToHexStringLower(SHA256.HashData(SkillMd)), "skill") { Content = SkillMd }] }],
        Templates =
        [
            new TemplateDocument("extraction", "kb-x", JsonElement.Parse($$"""{"template":"prism.rag/1.0","kind":"extraction","name":"kb-x","skill":"contracts@sha256:{{studioVersion}}","scope":"document"}""")),
            new TemplateDocument("ingestion", "kb-r", JsonElement.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","name":"kb-r","stages":{"parse":{"parser":"pdf"},"extract":["kb-x"]}}""")),
        ],
        Datasets = [new DatasetRequest("handbook")],
        Sources = [new SourceRequest("handbook", "rss") { Settings = JsonElement.Parse("""{"url":"https://news.example/feed"}"""), Schedule = "0 * * * *" }],
        Memories = [new MemoryRequest("support") { Extraction = "kb-x", Settings = JsonElement.Parse("""{"extract":["semantic"]}""") }],
        Pins = [new DatasetPin("handbook") { Templates = ["kb-r", "builtin/general@1"] }],
    };

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task A_layer_is_stored_in_order_with_its_skill_at_prism_rags_version_and_a_repeat_makes_nothing_twice(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var studioVersion = new string('a', 64);

        var published = await rig.Plane.PublishAsync(ContextRig.Ana, binding, Plan(studioVersion), Ct);

        // The skill, with its files as a zip; Prism-RAG's version is its own hash of them, not Studio's.
        var version = rig.Rag.Skills["contracts"];
        version.Should().NotBe(studioVersion);
        published.Skills.Should().Equal(new Dictionary<string, string> { ["contracts"] = version });
        var put = rig.Rag.Requests.Single(r => r.Method == "PUT" && r.Path == "/rag/v1/skills/contracts/versions");
        put.Headers["Content-Type"].Should().Be("application/zip");

        // The extraction first, naming the skill at the version Prism-RAG stored; then the ingestion template that names the extraction.
        var drafts = rig.Rag.Requests.Where(r => r.Method == "PUT" && r.Path.EndsWith("/draft", StringComparison.Ordinal)).ToList();
        drafts.Select(r => r.Path).Should().Equal("/rag/v1/templates/extraction/kb-x/draft", "/rag/v1/templates/ingestion/kb-r/draft");
        JsonNode.Parse(drafts[0].Body)!["document"]!["skill"]!.GetValue<string>().Should().Be($"contracts@sha256:{version}");
        rig.Rag.Requests.ToList().FindIndex(r => r.Path == "/rag/v1/skills/contracts/versions").Should().BeLessThan(rig.Rag.Requests.ToList().FindIndex(r => r.Path.EndsWith("/draft", StringComparison.Ordinal)));
        published.Templates.Select(t => (t.Kind, t.Name)).Should().Equal(("extraction", "kb-x"), ("ingestion", "kb-r"));

        // The dataset made by name, the memory with the extraction at its identity and what it keeps, the source made and linked with its schedule.
        published.Datasets.Should().Equal(new Dictionary<string, string> { ["handbook"] = "ds_new" });
        JsonNode.Parse(rig.Rag.Requests.Single(r => r.Method == "POST" && r.Path == "/rag/v1/datasets").Body)!["sharingScope"]!.GetValue<string>().Should().Be("workspace");
        var memory = JsonNode.Parse(rig.Rag.Requests.Single(r => r.Method == "POST" && r.Path == "/rag/v1/memories").Body)!;
        memory["extractionTemplate"]!.GetValue<string>().Should().Be(published.Templates[0].Reference);
        memory["types"]![0]!.GetValue<string>().Should().Be("semantic");
        var link = JsonNode.Parse(rig.Rag.Requests.Single(r => r.Method == "POST" && r.Path == "/rag/v1/datasets/ds_new/data-sources").Body)!;
        link["schedule"]!.GetValue<string>().Should().Be("0 * * * *");
        rig.Rag.Made.Should().BeEquivalentTo(["dataset:handbook", "memory:support", "source:handbook-rss", "link:ds_new"]);

        // The pins by the dataset's identifier and each template of the layer by the reference of its stored version; another template as named.
        var pin = published.Pins.Should().ContainSingle().Subject;
        pin.Dataset.Should().Be("ds_new");
        pin.Templates.Should().Equal(published.Templates[1].Reference, "builtin/general@1");
        published.Templates[1].Reference.Should().StartWith("kb-r@sha256:");

        // Repeated: the source exists by name and is linked, the template's identity is the same, and nothing new is made but the recorded host's
        // dataset and memory, which it does not list back.
        var again = await rig.Plane.PublishAsync(ContextRig.Ana, binding, Plan(studioVersion) with { Datasets = [new DatasetRequest("handbook") { Existing = "ds_new" }], Memories = [] }, Ct);
        again.Templates.Should().Equal(published.Templates);
        rig.Rag.Made.Should().HaveCount(4, "the source is found by name and its link by its data source");
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task A_template_prism_rag_refuses_is_rejected_with_its_findings_by_template(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        rig.Rag.Refused["ingestion/kb-r"] = "No chunker 'semantic'.";

        var publishing = async () => await rig.Plane.PublishAsync(ContextRig.Ana, binding, Plan(new string('b', 64)) with { Skills = [], Sources = [], Memories = [], Datasets = [] }, Ct);

        var error = (await publishing.Should().ThrowAsync<PlaneException>()).Which.Error;
        error.Code.Should().Be(StudioErrors.ContextRejected);
        error.Details["name"].Should().Be("kb-r");
        error.Fields.Should().ContainSingle().Which.Should().Be(new FieldError("/templates/1/stages/chunk/chunker", "TPL-210", "No chunker 'semantic'."));
        rig.Rag.Requests.Should().NotContain(r => r.Path == "/rag/v1/datasets" && r.Method == "POST", "nothing after the refused template is sent");
    }

    [Fact]
    public async Task A_skill_whose_files_were_not_read_is_refused_before_anything_is_sent()
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var plan = Plan(new string('c', 64));
        plan = plan with { Skills = [plan.Skills[0] with { Files = [plan.Skills[0].Files[0] with { Content = null }] }] };

        var publishing = async () => await rig.Plane.PublishAsync(ContextRig.Ana, ContextRig.Remote, plan, Ct);

        (await publishing.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.ContextRejected);
        rig.Rag.Requests.Should().NotContain(r => r.Path.StartsWith("/rag/v1/skills", StringComparison.Ordinal) || r.Path.StartsWith("/rag/v1/templates", StringComparison.Ordinal));
    }

    [Fact]
    public void What_the_publication_stores_first_is_not_an_error_of_validation()
    {
        var siblings = new HashSet<string>(StringComparer.Ordinal) { "kb-x", "kb-c" };
        var ingestion = new TemplateDocument("ingestion", "kb-r", JsonElement.Parse("""{"stages":{"extract":["kb-x","elsewhere"],"compile":"kb-c","enrich":[{"skill":"builtin/claims"}]}}"""));
        var extraction = new TemplateDocument("extraction", "kb-x", JsonElement.Parse("""{"skill":"contracts@sha256:aa"}"""));

        ContextPlane.StoredFirst(ingestion, "TPL-401", "/stages/extract/0", siblings).Should().BeTrue("the extraction is published just before");
        ContextPlane.StoredFirst(ingestion, "TPL-401", "/stages/compile", siblings).Should().BeTrue();
        ContextPlane.StoredFirst(ingestion, "TPL-401", "/stages/extract/1", siblings).Should().BeFalse("a template of no layer is Prism-RAG's to have");
        ContextPlane.StoredFirst(ingestion, "TPL-402", "/stages/enrich/0/skill", siblings).Should().BeFalse("a skill of Prism-RAG's own");
        ContextPlane.StoredFirst(extraction, "TPL-402", "/skill", siblings).Should().BeTrue("a skill of Studio's catalogue is stored first");
        ContextPlane.StoredFirst(new TemplateDocument("extraction", "y", JsonElement.Parse("""{"skill":"notes@2"}""")), "TPL-402", "/skill", siblings).Should().BeFalse();
        ContextPlane.StoredFirst(extraction, "TPL-210", "/skill", siblings).Should().BeFalse();
        ContextPlane.StoredFirst(extraction, "TPL-402", "/nowhere/0", siblings).Should().BeFalse();
        ContextPlane.At(JsonElement.Parse("""{"a~/b":[1,{"c":2}]}"""), "/a~0~1b/1/c")!.Value.GetInt32().Should().Be(2);
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task An_activation_is_previewed_by_the_datasets_documents_and_pins_then_reingests(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var pins = new[] { new DatasetPin("ds_a") { Templates = ["kb-r@sha256:" + new string('e', 64)] }, new DatasetPin("ds_b") { Templates = ["builtin/general@1"] } };

        var preview = await rig.Plane.PreviewActivationAsync(ContextRig.Ana, binding, pins, Ct);
        preview.Select(p => (p.Dataset, p.Documents)).Should().Equal(("ds_a", 4L), ("ds_b", 4L));
        rig.Rag.Requests.Should().NotContain(r => r.Method == "PUT", "a preview changes nothing");

        var only = await rig.Plane.ActivateAsync(ContextRig.Ana, binding, pins, ReapplyMode.NewDocuments, Ct);
        only.Should().OnlyContain(a => a.Affected == 2 && a.Reingesting == 0);
        rig.Rag.Requests.Should().NotContain(r => r.Path.EndsWith(":reapply", StringComparison.Ordinal));

        var all = await rig.Plane.ActivateAsync(ContextRig.Ana, binding, pins, ReapplyMode.AllDocuments, Ct);
        all.Should().OnlyContain(a => a.Reingesting == 1);
        rig.Rag.Requests.Count(r => r.Path.EndsWith("/documents:reapply", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public void A_skill_named_in_any_template_is_rewritten_and_nothing_else()
    {
        var template = JsonNode.Parse("""{"skill":"contracts@sha256:aa","stages":{"enrich":[{"skill":"contracts"},{"skill":"builtin/claims"}]},"note":"contracts"}""");
        ContextPlane.Rewrite(template, new Dictionary<string, string> { ["contracts@sha256:aa"] = "contracts@sha256:bb", ["contracts"] = "contracts@sha256:bb" });
        template!.ToJsonString().Should().Be("""{"skill":"contracts@sha256:bb","stages":{"enrich":[{"skill":"contracts@sha256:bb"},{"skill":"builtin/claims"}]},"note":"contracts"}""");
    }
}
