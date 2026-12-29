using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using static Prism.Studio.Nodes.Context.Tests.FlowRig;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>The retrieval node (T10.6; moved from Prism-RAG and re-enabled against the plane's fake of <c>Prism.Studio.Testing</c>): one retrieval as
/// the run's user with the pinned template, its passages, formatted context and sources, the port <c>empty</c>, the numbering across nodes, and the
/// plane's errors as the node's.</summary>
[Trait("Category", "Unit")]
public sealed class RetrievalNodeTests
{
    [Fact]
    public async Task The_query_datasets_template_and_number_are_passed_as_the_runs_user()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);

        var run = await RunAsync(Chain(Retrieval("find", new { query = "About {{sys.query}}", topK = 3 })), services, Ask("annual leave"));

        run.Failures.Should().BeEmpty();
        var (by, request) = plane.Retrievals.Should().ContainSingle().Subject;
        (request.Question, request.Template, request.TopN, request.History).Should().Be(("About annual leave", Pinned, 3, (IReadOnlyList<ContextTurn>?)null));
        request.Datasets.Should().Equal("ds_handbook");
        (by.Subject, by.Kind).Should().Be(("user:ana", PrincipalKind.User));
        by.Permissions.Should().BeEquivalentTo(Knowledge.KnowledgeRuntime.ReaderPermissions, "a person reads as a reader, so that Prism-RAG's grants decide");
    }

    [Fact]
    public async Task The_passages_their_context_and_sources_are_written_numbered()
    {
        await using var services = Services(KnowledgeRig.Plane());

        var run = await RunAsync(Chain(Retrieval("find")), services, Ask("How much annual leave and parental leave is there?"));

        run.Completed.Should().Equal("begin:default", "find:default");
        var outputs = run.Outputs("find");
        outputs.GetProperty("passages").EnumerateArray().Select(p => (p.GetProperty("number").GetInt32(), p.GetProperty("chunk").GetString())).Should().Equal((1, "c1"), (2, "c2"));
        var first = outputs.GetProperty("sources")[0];
        (first.GetProperty("documentName").GetString(), first.GetProperty("pages")[0].GetInt32(), first.GetProperty("dataset").GetString()).Should().Be(("Handbook.pdf", 3, "ds_handbook"));
        var context = outputs.GetProperty("context").GetString()!;
        context.Should().Contain("[1] Handbook.pdf, page 3\nAnnual leave is twenty-five days").And.Contain("[2] Handbook.pdf, page 7").And.EndWith(Knowledge.KnowledgeRuntime.CitationInstruction);
        outputs.GetProperty("passages")[0].TryGetProperty("ref", out _).Should().BeFalse("a passage's signed handle never reaches the flow's state");
    }

    [Fact]
    public async Task Nothing_found_no_datasets_and_no_query_take_the_port_empty_and_are_not_errors()
    {
        await using var services = Services(KnowledgeRig.Plane());

        var nothing = await RunAsync(Chain(Retrieval("find")), services, Ask("quarterly expenses"));
        var noDatasets = await RunAsync(Chain(Node("find", "retrieval", new { binding = "main", datasets = Array.Empty<string>() })), services, Ask("annual leave"));
        var noQuery = await RunAsync(Chain(Retrieval("find")), services, Ask(string.Empty));

        foreach (var run in new[] { nothing, noDatasets, noQuery })
        {
            run.Failures.Should().BeEmpty();
            run.Completed.Should().Contain("find:empty");
            run.Outputs("find").GetProperty("passages").GetArrayLength().Should().Be(0);
            run.Outputs("find").GetProperty("context").GetString().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_second_retrieval_numbers_its_passages_after_the_first_and_a_passage_found_again_keeps_its_number()
    {
        var passages = new InMemoryRunPassages();
        await using var services = Services(KnowledgeRig.Plane(), passages: passages);

        var run = await RunAsync(Chain(Retrieval("one", new { query = "annual" }), Retrieval("two", new { query = "parental" }), Retrieval("three", new { query = "annual parental" })),
            services, Ask("leave"));

        run.Failures.Should().BeEmpty();
        Numbers(run, "one").Should().Equal(1);
        Numbers(run, "two").Should().Equal(2);
        Numbers(run, "three").Should().Equal(1, 2);
        var recorded = await passages.ListAsync(KnowledgeRig.Acme, Run().Run, KnowledgeRig.Ct);
        recorded.Select(p => (p.Number, p.Binding, p.Chunk, p.Ref)).Should().Equal((1, "main", "c1", "ref-c1"), (2, "main", "c2", "ref-c2"));

        static IEnumerable<int> Numbers(FlowRun run, string node) => run.Outputs(node).GetProperty("passages").EnumerateArray().Select(p => p.GetProperty("number").GetInt32());
    }

    [Fact]
    public async Task An_apps_principal_reads_only_its_scope_and_a_run_without_anyone_reads_nothing()
    {
        var plane = KnowledgeRig.Plane();
        var app = new Principal(KnowledgeRig.Acme, "app:helpdesk", PrincipalKind.App);
        await using var scoped = Services(plane, identities: new FixedIdentities(new RunIdentity(app) { Datasets = ["ds_handbook"] }));
        await using var outside = Services(plane, identities: new FixedIdentities(new RunIdentity(app) { Datasets = ["ds_other"] }));
        await using var nobody = Services(plane);

        var within = await RunAsync(Chain(Retrieval("find", null, "ds_handbook", "ds_finance")), scoped, Ask("annual leave and annual budgets", user: null));
        var none = await RunAsync(Chain(Retrieval("find", null, "ds_handbook", "ds_finance")), outside, Ask("annual leave", user: null));
        var anonymous = await RunAsync(Chain(Retrieval("find")), nobody, Ask("annual leave", user: null));

        within.Failures.Should().BeEmpty();
        var (by, request) = plane.Retrievals.Should().ContainSingle().Subject;
        by.Subject.Should().Be("app:helpdesk");
        request.Datasets.Should().Equal(["ds_handbook"], "an app's principal retrieves within app_principal_scope");
        none.Completed.Should().Contain("find:empty");
        anonymous.Failures.Should().ContainSingle().Which.Should().StartWith(ContextCalls.NoIdentityCode);
    }

    [Fact]
    public async Task The_conversation_is_sent_only_when_the_node_asks_for_it()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);
        HistoryMessage[] history = [new("user", "Hello"), new("assistant", "Hi, how can I help?")];

        await RunAsync(Chain(Retrieval("find", new { history = true })), services, Ask("annual leave", history: history));
        await RunAsync(Chain(Retrieval("find")), services, Ask("annual leave", history: history));

        var requests = plane.Retrievals.Select(r => r.Request).ToList();
        requests[0].History!.Select(t => (t.Role, t.Text)).Should().Equal(("user", "Hello"), ("assistant", "Hi, how can I help?"));
        requests[1].History.Should().BeNull();
    }

    [Fact]
    public async Task A_refused_retrieval_fails_the_node_an_outage_may_pass_and_a_host_without_the_context_nodes_has_none()
    {
        var refused = KnowledgeRig.Plane();
        refused.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.AuthComponentRefused, "Prism-RAG refused the call."));
        var down = KnowledgeRig.Plane();
        down.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "Prism-RAG is down."));
        await using var refusing = Services(refused);
        await using var unavailable = Services(down);

        var failed = await RunAsync(Chain(Retrieval("find")), refusing, Ask("annual leave"));
        var passing = await RunAsync(Chain(Retrieval("find", new { onError = new { retries = 1, action = "branch" } })), unavailable, Ask("annual leave"));
        var unloaded = await RunAsync(Chain(Retrieval("find")), new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider(), Ask("annual leave"));

        failed.Failures.Should().ContainSingle().Which.Should().StartWith(StudioErrors.AuthComponentRefused);
        passing.Completed.Should().Contain("find:error");
        passing.Outputs("find").GetProperty("error").GetProperty("attempts").GetInt32().Should().Be(2, "an outage is tried again by the node's policy");
        unloaded.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
        (await RunAsync(Chain(Node("find", "retrieval", new { datasets = new[] { "ds_handbook" } })), refusing, Ask("annual leave"))).Failures
            .Should().ContainSingle("a node without a binding fails on its input").Which.Should().StartWith(RunLimits.InputFailedCode);
    }

    [Fact]
    public void The_context_numbers_each_passage_with_its_document_and_pages()
    {
        var text = RetrievalNodeFactory.Format([KnowledgeRig.Passage("c1", "One."), new ContextPassage("c2", "Two.", "ds", "doc") { Pages = [] }], [4, 5]);

        text.Should().StartWith("The passages below come from the documents of a context layer.");
        text.Should().Contain("[4] Handbook.pdf, page 3\nOne.").And.Contain("[5] doc\nTwo.");
    }
}
