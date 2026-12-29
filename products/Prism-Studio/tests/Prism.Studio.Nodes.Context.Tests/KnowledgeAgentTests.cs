using System.Text.Json;
using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5, runtime against Prism-RAG's own host in containers with a small corpus: an agent with knowledge of a published layer answers from
/// the handbook; the retrieval was made with the retrieval template's identity the agent was published with; Prism-RAG attributes the answer's
/// statements to the very passages the run retrieved, by their handles.</summary>
[Collection(PrismRagCollection.Name)]
[Trait("Category", "Runtime")]
public sealed class KnowledgeAgentTests(PrismRagHost host)
{
    [Fact]
    public async Task An_agent_answers_from_the_corpus_and_its_citations_point_at_the_passages_retrieved()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var plane = new RecordingPlane(corpus.Rig.Plane);
        var passages = new InMemoryRunPassages();
        var agent = KnowledgeRig.Agent("hr--handbook", KnowledgeRig.Knowledge(retrieval: corpus.Retrieval, datasets: [corpus.Handbook]));
        await using var agents = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Annual leave is twenty-five days a year [1].")], passages: passages);

        var run = await KnowledgeRig.AskAsync(agents, agent, "How many days of annual leave do I get?", "user:bo");

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Should().ContainSingle().Which.Template.Should().Be(corpus.Retrieval, "the retrieval used the pinned template identity");
        var seen = string.Join("\n", KnowledgeRig.Seen(agents));
        seen.Should().Contain("twenty-five days a year", await host.LogsAsync());
        var sources = run.Result.Sources;
        sources.Should().NotBeEmpty().And.OnlyContain(s => s.Dataset == corpus.Handbook && s.DocumentName == "Handbook.txt");

        var recorded = await passages.ListAsync(KnowledgeRig.Acme, new RunId(run.Result.Run.Value), KnowledgeRig.Ct);
        recorded.Select(p => p.Number).Should().Equal(sources.Select(s => s.Number));
        recorded.Should().OnlyContain(p => p.Ref != null && p.Binding == "main");

        var reader = Knowledge.KnowledgeRuntime.UserPrincipal(KnowledgeRig.Acme, "user:bo");
        var cited = await corpus.Rig.Plane.AttributeCitationsAsync(reader, "main", new CitationRequest(run.Output!.Replace("[1]", "[ID:1]", StringComparison.Ordinal),
            [.. recorded.Select(p => JsonSerializer.SerializeToElement(new { id = p.Number, @ref = p.Ref }))]), KnowledgeRig.Ct);
        cited.Text.Should().Be("Annual leave is twenty-five days a year.");
        var span = cited.Citations.EnumerateArray().Should().ContainSingle().Subject;
        span.GetProperty("sources").EnumerateArray().Select(n => n.GetInt32()).Should().Equal(1);
        var source = cited.Sources.EnumerateArray().Should().ContainSingle().Subject;
        source.GetProperty("chunkId").GetString().Should().Be(sources[0].Chunk, "the citation points at the passage the run retrieved");
        source.GetProperty("documentName").GetString().Should().Be("Handbook.txt");
    }
}

/// <summary>A context plane that records the retrievals it passes on.</summary>
internal sealed class RecordingPlane(IContextPlane inner) : IContextPlane
{
    public System.Collections.Concurrent.ConcurrentQueue<ContextRetrievalRequest> Retrievals { get; } = new();

    /// <summary>A refusal a test makes of a retrieval before it is passed on, such as Prism-RAG's answer to a dataset the caller cannot see.</summary>
    public Func<ContextRetrievalRequest, Exception?>? Refuse { get; init; }

    public string Component => inner.Component;

    public bool IsAvailable => inner.IsAvailable;

    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => inner.CheckAsync(ct);

    public IReadOnlyList<string> Bindings(WorkspaceId workspace) => inner.Bindings(workspace);

    public ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct) => inner.CheckBindingAsync(by, binding, ct);

    public ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct) => inner.GetCatalogueAsync(by, binding, ct);

    public ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct) =>
        inner.ValidateTemplatesAsync(by, binding, templates, ct);

    public ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct) => inner.TestTemplateAsync(by, binding, request, ct);

    public ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct) => inner.PublishAsync(by, binding, plan, ct);

    public ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct) =>
        inner.PreviewActivationAsync(by, binding, pins, ct);

    public ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct) =>
        inner.ActivateAsync(by, binding, pins, reapply, ct);

    public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct) => inner.AttributeCitationsAsync(by, binding, request, ct);

    public ValueTask<ContextRetrieval> RetrieveAsync(Principal by, string binding, ContextRetrievalRequest request, CancellationToken ct)
    {
        Retrievals.Enqueue(request);
        return Refuse?.Invoke(request) is { } refusal ? throw refusal : inner.RetrieveAsync(by, binding, request, ct);
    }

    public ValueTask<IReadOnlyList<ContextMemoryItem>> SearchMemoryAsync(Principal by, string binding, string memory, ContextMemoryQuery query, CancellationToken ct) =>
        inner.SearchMemoryAsync(by, binding, memory, query, ct);

    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct) =>
        inner.WriteMemoryAsync(by, binding, memory, messages, ct);

    public ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct) => inner.EnsureTenantAsync(by, binding, limits, ct);

    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct) => inner.EraseTenantAsync(by, binding, ct);

    public ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct) => inner.ForgetUserAsync(by, binding, subject, ct);

    public ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct) => inner.ForwardAsync(by, binding, request, ct);
}
