using System.Text.Json;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Planes;
using static Prism.Studio.Nodes.Context.Tests.FlowRig;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>The answer node (T10.6; L05, section 6; L07, section 5) against the plane's fake: one <c>POST /answers</c> as the run's user with the pinned
/// template and the conversation, its pieces streamed when <c>showOutput</c>, Prism-RAG's citations and sources as its outputs and as the turn's, and
/// the port <c>unsupported</c> for an answer the documents do not support.</summary>
[Trait("Category", "Unit")]
public sealed class AnswerNodeTests
{
    private static object Answer(object? extra = null) =>
        Node("reply", "answer", Merge(new { binding = "main", retrieval = Pinned, datasets = new[] { "ds_handbook" } }, extra));

    [Fact]
    public async Task An_answer_is_streamed_with_its_citations_and_sources_and_the_conversation_is_sent()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);

        var run = await RunAsync(Chain(Answer()), services, Ask("How many annual days?", history: [new("user", "Hello"), new("assistant", "Hi.")]));

        run.Failures.Should().BeEmpty();
        run.Completed.Should().Equal("begin:default", "reply:default");
        string.Concat(run.Deltas).Should().Be("Annual leave is twenty-five days a year, booked through the portal.");
        run.Deltas.Should().HaveCount(2, "the answer is streamed as Prism-RAG writes it");
        var (by, request) = plane.Answers.Should().ContainSingle().Subject;
        (by.Subject, request.Question, request.Template).Should().Be(("user:ana", "How many annual days?", Pinned));
        request.Datasets.Should().Equal("ds_handbook");
        request.History!.Select(t => t.Role).Should().Equal("user", "assistant");
        var outputs = run.Outputs("reply");
        outputs.GetProperty("text").GetString().Should().Be(string.Concat(run.Deltas));
        outputs.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
        var source = outputs.GetProperty("sources")[0];
        (source.GetProperty("binding").GetString(), source.GetProperty("documentName").GetString()).Should().Be(("main", "Handbook.pdf"));
        source.TryGetProperty("ref", out _).Should().BeFalse();
        var cited = run.Events.OfType<NodeCitationsEvent>().Should().ContainSingle().Subject;
        cited.NodeId.Should().Be("reply");
        JsonElement.Parse(cited.Sources)[0].GetProperty("chunkId").GetString().Should().Be("c1");
        JsonElement.Parse(cited.Citations).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task An_answer_not_shown_streams_nothing_and_leaves_the_turns_citations_alone()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);

        var run = await RunAsync(Chain(Answer(new { showOutput = false, history = false, question = "About {{sys.query}}" })), services, Ask("annual leave", history: [new("user", "Hello")]));

        run.Deltas.Should().BeEmpty();
        run.Events.OfType<NodeCitationsEvent>().Should().BeEmpty();
        run.Outputs("reply").GetProperty("text").GetString().Should().Contain("twenty-five days");
        var request = plane.Answers.Single().Request;
        (request.Question, request.History).Should().Be(("About annual leave", (IReadOnlyList<ContextTurn>?)null));
    }

    [Fact]
    public async Task An_answer_without_sources_or_with_statements_removed_takes_the_port_unsupported()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);
        var revised = KnowledgeRig.Plane();
        revised.Answer = (_, passages) =>
        [
            .. Testing.FakeContextPlane.Answered(passages).Where(e => e.Type != ContextAnswerEvents.Completed),
            new ContextAnswerEvent(ContextAnswerEvents.Usage, JsonSerializer.SerializeToElement(new { inputTokens = 120, outputTokens = 30 })),
            new ContextAnswerEvent(ContextAnswerEvents.Completed, JsonSerializer.SerializeToElement(new
            {
                text = "Annual leave is twenty-five days.",
                citations = Array.Empty<object>(),
                sources = new[] { new { id = 1, chunkId = "c1", document = "doc_handbook", @ref = "ref-c1" } },
                unsupported = new[] { new { text = "It can be carried over.", reason = "unsupported" } },
            })),
        ];
        await using var checking = Services(revised);

        var nothing = await RunAsync(Chain(Answer()), services, Ask("quarterly expenses"));
        var removed = await RunAsync(Chain(Answer()), checking, Ask("annual leave"));
        var outside = await RunAsync(Chain(Answer()), Services(plane, identities: new FixedIdentities(new RunIdentity(new Principal(KnowledgeRig.Acme, "app:x", PrincipalKind.App)) { Datasets = [] })),
            Ask("annual leave", user: null));

        nothing.Completed.Should().Contain("reply:unsupported");
        nothing.Outputs("reply").GetProperty("text").GetString().Should().Be("The documents do not answer this question.");
        removed.Completed.Should().Contain("reply:unsupported");
        removed.Events.OfType<NodeCompletedEvent>().Single(e => e.NodeId == "reply").Usage.Should().Be(new NodeUsage(120, 30));
        outside.Completed.Should().Contain("reply:unsupported");
        outside.Outputs("reply").GetProperty("text").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_answer_fails_the_node_and_one_without_a_question_or_a_completion_too()
    {
        var refused = KnowledgeRig.Plane();
        refused.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.AuthComponentRefused, "Refused."));
        var cut = KnowledgeRig.Plane();
        cut.Answer = (_, passages) => [.. Testing.FakeContextPlane.Answered(passages).Where(e => e.Type != ContextAnswerEvents.Completed)];
        await using var refusing = Services(refused);
        await using var cutting = Services(cut);

        var failed = await RunAsync(Chain(Answer()), refusing, Ask("annual leave"));
        var unfinished = await RunAsync(Chain(Answer()), cutting, Ask("annual leave"));
        var blank = await RunAsync(Chain(Answer()), cutting, Ask(string.Empty));

        failed.Failures.Should().ContainSingle().Which.Should().StartWith(StudioErrors.AuthComponentRefused);
        unfinished.Failures.Should().ContainSingle().Which.Should().StartWith(StudioErrors.ContextUnavailable);
        blank.Failures.Should().ContainSingle().Which.Should().StartWith(RunLimits.InputFailedCode);
    }
}
