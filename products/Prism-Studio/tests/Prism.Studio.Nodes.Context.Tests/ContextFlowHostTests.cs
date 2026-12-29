using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Planes;
using Prism.Studio.Runtime.Flows;
using Prism.Studio.TestSupport;
using static Prism.Studio.Nodes.Context.Tests.FlowRig;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.6, runtime against Prism-RAG's own host in containers with a small corpus, through the real context plane: a flow of <c>retrieval</c>
/// then <c>model</c> answers from the corpus; <c>answer</c> streams Prism-RAG's answer and cites it; <c>memory-write</c> replayed after a crash writes
/// once.</summary>
[Collection(PrismRagCollection.Name)]
[Trait("Category", "Runtime")]
public sealed class ContextFlowHostTests(PrismRagHost host)
{
    [Fact]
    public async Task A_flow_of_retrieval_then_model_answers_from_the_corpus()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var models = new FakeModels(prompt => prompt.Prompt.Split('\n').FirstOrDefault(l => l.Contains("twenty-five", StringComparison.Ordinal)) is { } line
            ? line.Split('.')[0] + " [1]."
            : "The documents do not say.");
        await using var services = Services(corpus.Rig.Plane, models: models);

        var run = await RunAsync(Chain(
            Node("find", "retrieval", new { binding = "main", retrieval = corpus.Retrieval, datasets = new[] { corpus.Handbook }, topK = 4 }),
            Node("say", "model", new { model = "default", prompt = "{{find.context}}\n\nQuestion: {{sys.query}}" })), services, Ask("How many days of annual leave do I get?"));

        run.Failures.Should().BeEmpty(await host.LogsAsync());
        run.Completed.Should().Equal("begin:default", "find:default", "say:default");
        var found = run.Outputs("find");
        found.GetProperty("sources").EnumerateArray().Should().NotBeEmpty().And.OnlyContain(s => s.GetProperty("dataset").GetString() == corpus.Handbook);
        found.GetProperty("context").GetString().Should().Contain("[1] Handbook.txt");
        models.Calls.Should().ContainSingle().Which.Prompt.Prompt.Should().Contain("twenty-five days a year", "the model is given the passages retrieved");
        run.Outputs("say").GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days a year, booked through the holiday portal [1].");
    }

    [Fact]
    public async Task An_answer_streams_and_cites_the_passages_of_the_corpus()
    {
        var corpus = await RagCorpus.ForAsync(host);
        await using var services = Services(corpus.Rig.Plane);

        var run = await RunAsync(Chain(Node("reply", "answer", new { binding = "main", retrieval = corpus.Retrieval, datasets = new[] { corpus.Handbook } })), services,
            Ask("How many days of annual leave do I get?"));

        run.Failures.Should().BeEmpty(await host.LogsAsync());
        run.Completed.Should().Contain("reply:default");
        run.Deltas.Should().NotBeEmpty("the answer is streamed as Prism-RAG writes it");
        var outputs = run.Outputs("reply");
        outputs.GetProperty("text").GetString().Should().Contain("twenty-five days a year");
        var span = outputs.GetProperty("citations").EnumerateArray().Should().ContainSingle().Subject;
        var number = span.GetProperty("sources")[0].GetInt32();
        var source = outputs.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("id").GetInt32() == number);
        (source.GetProperty("documentName").GetString(), source.GetProperty("dataset").GetString(), source.GetProperty("binding").GetString())
            .Should().Be(("Handbook.txt", corpus.Handbook, "main"));
        run.Events.OfType<NodeCitationsEvent>().Should().ContainSingle("the turn's citations are Prism-RAG's own");
    }

    [Fact]
    public async Task A_memory_write_replayed_after_a_crash_writes_once()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var ct = KnowledgeRig.Ct;
        var made = await RagCorpus.SendAsync(corpus.Rig, HttpMethod.Post, "rag/v1/memories", new JsonObject { ["name"] = "flow" + Guid.NewGuid().ToString("N")[..6] }, ct);
        var memory = made.GetProperty("id").GetString()!;
        var ledger = new InMemoryRunEffectLedger();
        var identities = new FixedIdentities(new RunIdentity(PlaneRig.Ana));
        var flow = Chain(Node("remember", "memory-write", new { binding = "main", memory, content = "I work on {{sys.query}}." }));
        await using var services = Services(corpus.Rig.Plane, identities: identities, ledger: ledger);

        var first = await RunAsync(flow, services, Ask("Fridays"), Run("run_crash"));

        // The process stops after the write and before the step's checkpoint: the step is replayed from the last checkpoint, with the same ledger.
        var replayed = await RunAsync(flow, services, Ask("Fridays"), Run("run_crash"));

        first.Failures.Should().BeEmpty(await host.LogsAsync());
        first.Outputs("remember").GetProperty("written").GetInt32().Should().Be(1);
        replayed.Failures.Should().BeEmpty();
        replayed.Outputs("remember").GetProperty("written").GetInt32().Should().Be(1);
        var messages = await RagCorpus.SendAsync(corpus.Rig, HttpMethod.Get, $"rag/v1/memories/{memory}/messages", null, ct);
        var items = messages.ValueKind == JsonValueKind.Array ? messages : messages.GetProperty("items");
        items.EnumerateArray().Select(m => m.GetProperty("content").GetString()).Should().Equal(["I work on Fridays."], "the replayed step wrote nothing again");
    }
}
