using System.Text;
using System.Text.Json;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>The context plane's contract suite (T10.1; L06, section 1), run on both bindings, over HTTP and in process, against a recorded Prism-RAG host:
/// every member answers in Studio's terms, and the identity Prism-RAG sees is the person's, with their groups, never the service's. Publication and
/// activation against Prism-RAG's own host in a container are <see cref="PrismRagHostTests"/> (T10.4).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Contract")]
public sealed class ContextPlaneContractTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Bindings => [ContextRig.Remote, ContextRig.Local];

    private static TemplateDocument Template(string name = "contracts") =>
        new("ingestion", name, JsonElement.Parse("""{"version":1,"stages":[{"parse":{"parser":"pdf"}},{"chunk":{"chunker":"none"}}]}"""));

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task Every_member_answers_in_studios_terms(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var plane = rig.Plane;
        plane.IsAvailable.Should().BeTrue();
        plane.Component.Should().Be("prism-rag");

        var health = await plane.CheckBindingAsync(ContextRig.Ana, binding, Ct);
        health.Should().Be(new PlaneHealth(Reachable: true, Version: "1.0.0", Supported: true));
        plane.Bindings(ContextRig.Acme).Should().BeEquivalentTo([ContextRig.Remote, ContextRig.Local]);

        var catalogue = await plane.GetCatalogueAsync(ContextRig.Ana, binding, Ct);
        catalogue.Parsers.Should().ContainSingle(p => p.Id == "pdf" && p.Name == "PDF");
        catalogue.Parsers[0].SettingsSchema.GetProperty("properties").TryGetProperty("ocr", out _).Should().BeTrue();
        catalogue.Chunkers.Select(c => c.Id).Should().Equal("token");
        catalogue.Enrichers.Select(c => c.Id).Should().Equal("keywords");
        catalogue.Compilers.Select(c => c.Id).Should().Equal("graph");
        catalogue.Functions.Should().ContainSingle(f => f.Id == "dates.normalise" && f.Name == "Normalises dates");
        catalogue.Strategies.Select(c => c.Id).Should().Equal("hybrid");
        catalogue.ETag.Should().NotBeNullOrEmpty();

        var findings = await plane.ValidateTemplatesAsync(ContextRig.Ana, binding, [Template()], Ct);
        findings.Should().ContainSingle();
        findings[0].Code.Should().Be("TPL-210");
        findings[0].Pointer.Should().Be("/templates/0/stages/1/chunker");
        findings[0].Arguments.Should().Contain("template", "contracts");

        var tried = await plane.TestTemplateAsync(ContextRig.Ana, binding, new TemplateTestRequest(Template()) { SampleContent = "Page 1"u8.ToArray(), SampleName = "contract.txt", SampleMediaType = "text/plain" }, Ct);
        tried.Stages.Select(s => s.Stage).Should().Equal("parse", "chunk");
        tried.Stages[0].Error.Should().BeNull();
        tried.Stages[0].Output.GetProperty("blocks")[0].GetString().Should().Be("Page 1");
        tried.Stages[1].Error.Should().Be("The sample has no text.");

        var plan = new ContextPlan
        {
            Binding = binding,
            Templates = [Template()],
            Datasets = [new DatasetRequest("existing"), new DatasetRequest("contracts") { EmbeddingModel = "text-embedding-3-small" }],
            Memories = [new MemoryRequest("support")],
        };
        var published = await plane.PublishAsync(ContextRig.Ana, binding, plan, Ct);
        published.Templates.Should().ContainSingle(t => t.Kind == "ingestion" && t.Name == "contracts" && t.Identity.StartsWith("sha256:", StringComparison.Ordinal));
        published.Datasets.Should().Equal(new Dictionary<string, string> { ["existing"] = "ds_existing", ["contracts"] = "ds_new" });
        published.Memories.Should().ContainKey("support");
        rig.Rag.Made.Should().BeEquivalentTo(["dataset:contracts", "memory:support"], "an existing dataset is used, not made again");
        var again = await plane.PublishAsync(ContextRig.Ana, binding, plan with { Datasets = [], Memories = [] }, Ct);
        again.Templates.Should().ContainSingle().Which.Identity.Should().Be(published.Templates[0].Identity, "the same template publishes to the same identity");

        var pin = new DatasetPin("ds_new") { Templates = [published.Templates[0].Reference] };
        (await plane.PreviewActivationAsync(ContextRig.Ana, binding, [pin], Ct)).Should().ContainSingle().Which.Documents.Should().Be(4);
        var activated = await plane.ActivateAsync(ContextRig.Ana, binding, [pin], ReapplyMode.AllDocuments, Ct);
        activated.Should().ContainSingle().Which.Should().Match<DatasetActivation>(a => a.Dataset == "ds_new" && a.Affected == 2 && a.Reingesting == 1);
        rig.Rag.Requests.Should().Contain(r => r.Method == "PUT" && r.Path == "/rag/v1/datasets/ds_new/templates" && r.Body.Contains(pin.Templates[0], StringComparison.Ordinal));
        rig.Rag.Requests.Should().Contain(r => r.Method == "POST" && r.Path == "/rag/v1/datasets/ds_new/documents:reapply");

        var cited = await plane.AttributeCitationsAsync(ContextRig.Ana, binding,
            new CitationRequest("Refunds take 14 days [ID:1].", [JsonElement.Parse("\"chunk-handle-1\"")]), Ct);
        cited.Citations.GetArrayLength().Should().Be(1);
        cited.Sources[0].GetProperty("document").GetString().Should().Be("doc_refunds");

        await plane.EnsureTenantAsync(ContextRig.Ana, binding, new ContextLimits { Documents = 1000, Datasets = 5 }, Ct);
        rig.Rag.Tenants.Should().ContainKey("acme");
        rig.Rag.Tenants["acme"]["documents"]!.GetValue<long>().Should().Be(1000);

        var forgotten = await plane.ForgetUserAsync(ContextRig.Ana, binding, "user:ana", Ct);
        forgotten.Removed.Should().Contain("memory_messages", 2).And.Contain("memory_items", 3);

        var erased = await plane.EraseTenantAsync(ContextRig.Ana, binding, Ct);
        erased.Completed.Should().BeTrue();
        erased.Operation.Should().NotBeNull();
        rig.Rag.Tenants.Should().NotContainKey("acme");

        var forwarded = await plane.ForwardAsync(ContextRig.Ana, binding, new ForwardedRequest("GET", "/rag/v1/datasets/ds_new/documents") { Query = "?limit=5" }, Ct);
        forwarded.Status.Should().Be(200);
        await using (forwarded.Body)
        {
            (await new StreamReader(forwarded.Body!).ReadToEndAsync(Ct)).Should().Contain("\"dataset\":\"ds_new\"");
        }

        rig.Rag.Requests.Should().Contain(r => r.Path == "/rag/v1/datasets/ds_new/documents" && r.Query == "?limit=5");
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task The_identity_prism_rag_sees_is_the_persons_with_their_groups_never_the_services(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        await rig.Plane.GetCatalogueAsync(ContextRig.Ana, binding, Ct);
        await rig.Plane.ForwardAsync(ContextRig.Ana, binding, new ForwardedRequest("GET", "/rag/v1/datasets/ds/documents"), Ct);

        rig.Rag.Seen.Should().NotBeEmpty().And.OnlyContain(s =>
            s.Subject == "user:ana" && s.Tenant == "acme" && s.Kind == "user" && s.Audience == "prism-rag" && s.Issuer == RecordedRagHost.Issuer && s.Algorithm == "ES256");
        rig.Rag.Seen.Should().OnlyContain(s => s.Groups.SequenceEqual(new[] { "finance", "support" }));
        rig.Rag.Seen.Should().OnlyContain(s => s.Permissions.SequenceEqual(new[] { "rag.knowledge.create", "rag.knowledge.read", "rag.knowledge.write", "rag.sources.manage", "rag.templates.publish" }),
            "the token carries the builder's permissions in Prism-RAG, by Prism-RAG's own names, and no other component's");
        rig.Rag.Seen.Should().NotContain(s => s.Kind == "service" || s.Subject!.StartsWith("service", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task A_server_sent_stream_arrives_event_by_event(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        var response = await rig.Plane.ForwardAsync(ContextRig.Ana, binding,
            new ForwardedRequest("GET", "/rag/v1/datasets/ds/events") { Headers = [new("Accept", "text/event-stream")] }, Ct);
        response.Headers.Should().Contain(h => h.Key == "Content-Type" && h.Value.StartsWith("text/event-stream", StringComparison.Ordinal));
        await using var body = response.Body!;
        using var reader = new StreamReader(body, Encoding.UTF8);

        // The first event arrives while the host still waits to send the second.
        (await ReadEventAsync(reader)).Should().Contain("\"progress\":1");
        rig.Rag.NextEvent.Release();
        (await ReadEventAsync(reader)).Should().Contain("\"progress\":2");
        rig.Rag.NextEvent.Release();
        (await ReadEventAsync(reader)).Should().Contain("\"progress\":3");
    }

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task A_refusal_of_prism_rag_is_studios_error(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        rig.Rag.VerifyingKey = System.Security.Cryptography.ECDsa.Create();
        var refused = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, binding, Ct);
        (await refused.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.AuthComponentRefused);

        var unknown = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, "nowhere", Ct);
        (await unknown.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task An_unsupported_version_is_a_state_not_a_refusal()
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        rig.Rag.ApiVersion = "2.0.0";
        var health = await rig.Plane.CheckBindingAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        health.Reachable.Should().BeTrue();
        health.Supported.Should().BeFalse();
        health.Detail.Should().Contain("2.0.0");
        (await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct)).Parsers.Should().NotBeEmpty("an untested version is a warning, never a refusal");
    }

    [Fact]
    public async Task An_in_process_binding_on_a_host_that_embeds_no_prism_rag_is_unsupported()
    {
        await using var rig = await ContextRig.CreateAsync(postgres, embed: false);
        var health = await rig.Plane.CheckBindingAsync(ContextRig.Ana, ContextRig.Local, Ct);
        health.Should().Match<PlaneHealth>(h => !h.Reachable && !h.Supported && h.Detail!.Contains("role context", StringComparison.Ordinal));
        var call = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Local, Ct);
        (await call.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PlaneUnsupported);
    }

    [Fact]
    public async Task The_catalogue_is_kept_for_a_minute_and_then_asked_about_by_its_entity_tags()
    {
        await using var rig = await ContextRig.CreateAsync(postgres, o => o.CatalogueCacheFor = TimeSpan.Zero);
        var first = await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        var second = await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        second.ETag.Should().Be(first.ETag, "nothing changed: every part answered 304");
        rig.Rag.Requests.Count(r => r.Path.StartsWith("/rag/v1/catalog/", StringComparison.Ordinal) && r.Headers.ContainsKey("If-None-Match")).Should().Be(6);

        // A plugin added to Prism-RAG appears with no change to Studio.
        rig.Rag.ExtraChunkers.Add("semantic");
        var third = await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        third.Chunkers.Select(c => c.Id).Should().Equal("token", "semantic");
        third.ETag.Should().NotBe(first.ETag);

        await using var cached = await ContextRig.CreateAsync(postgres);
        await cached.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        var hits = cached.Rag.Hits;
        await cached.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        cached.Rag.Hits.Should().Be(hits, "within 60 seconds the catalogue is answered from the cache");
    }

    private static async Task<string> ReadEventAsync(StreamReader reader)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var lines = new StringBuilder();
        while (await reader.ReadLineAsync(limit.Token) is { } line)
        {
            if (line.Length == 0 && lines.Length > 0)
            {
                return lines.ToString();
            }

            lines.AppendLine(line);
        }

        return lines.ToString();
    }
}
