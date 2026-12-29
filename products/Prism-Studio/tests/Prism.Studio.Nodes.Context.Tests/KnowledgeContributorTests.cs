using System.Text.Json;
using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Planes;
using Prism.Studio.Runtime;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5, runtime against the plane's fake: the agent builder's handling of <c>context[]</c>. Knowledge retrieves before the model is called,
/// or as a tool the model calls, or both, with the plan's pinned retrieval template and datasets, as the run's principal; the passages reach the model
/// numbered, are the run's sources, and are recorded for the end of the turn.</summary>
[Trait("Category", "Runtime")]
public sealed class KnowledgeContributorTests
{
    private static CancellationToken Ct => KnowledgeRig.Ct;

    [Fact]
    public async Task Knowledge_as_a_provider_gives_the_model_numbered_passages_retrieved_with_the_pinned_template()
    {
        var plane = KnowledgeRig.Plane();
        var passages = new InMemoryRunPassages();
        var agent = KnowledgeRig.Agent("hr--assistant", KnowledgeRig.Knowledge());
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Annual leave is twenty-five days a year [1].")], passages: passages);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?");

        run.Status.Should().Be(RunStatus.Completed);
        var (by, request) = plane.Retrievals.Should().ContainSingle().Subject;
        request.Template.Should().Be(KnowledgeRig.Pinned, "the retrieval used the identity the agent was published with");
        request.Datasets.Should().Equal("ds_handbook");
        request.Question.Should().Be("How much annual leave do I get?");
        by.Subject.Should().Be("user:ana");
        by.Kind.Should().Be(PrincipalKind.User);
        by.Permissions.Should().BeEquivalentTo(KnowledgeRuntime.ReaderPermissions);

        var seen = string.Join("\n", KnowledgeRig.Seen(host));
        seen.Should().Contain("[1] Handbook.pdf, page 3\nAnnual leave is twenty-five days a year").And.Contain(KnowledgeRuntime.CitationInstruction);
        run.Result.Sources.Select(s => (s.Number, s.Chunk, s.Origin)).Should().Equal((1, "c1", "knowledge"), (2, "c2", "knowledge"));
        var recorded = await passages.ListAsync(KnowledgeRig.Acme, new RunId(run.Result.Run.Value), Ct);
        recorded.Should().Equal(new RunPassage(1, "main", "c1") { Ref = "ref-c1" }, new RunPassage(2, "main", "c2") { Ref = "ref-c2" });
    }

    [Fact]
    public async Task Knowledge_as_a_tool_is_called_by_the_model_and_its_passages_are_the_runs_sources()
    {
        var plane = KnowledgeRig.Plane();
        var agent = KnowledgeRig.Agent("hr--tools", KnowledgeRig.Knowledge(mode: "tools"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent],
        [
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = "parental leave weeks", ["top_n"] = 3 }),
            ScriptedResponse.WithText("Parental leave is paid for twenty-six weeks [1]."),
        ]);

        var run = await KnowledgeRig.AskAsync(host, agent, "Tell me about leave.");

        run.Status.Should().Be(RunStatus.Completed);
        run.ShouldHaveCalled("knowledge_search");
        var request = plane.Retrievals.Should().ContainSingle().Subject.Request;
        request.Question.Should().Be("parental leave weeks");
        request.TopN.Should().Be(3);
        request.Template.Should().Be(KnowledgeRig.Pinned);
        run.Result.Sources.Should().HaveCount(2).And.OnlyContain(s => s.Origin == "knowledge_search");
        string.Join("\n", KnowledgeRig.Seen(host)).Should().Contain("twenty-six weeks");
    }

    [Fact]
    public async Task Both_modes_add_the_provider_and_the_tool()
    {
        var plane = KnowledgeRig.Plane();
        var definition = await Build(plane, KnowledgeRig.Agent("hr--both", KnowledgeRig.Knowledge(mode: "both", onFailure: "fail"),
            KnowledgeRig.Knowledge(mode: "tools", datasets: "ds_finance")));

        definition.Context.Registrations.Select(r => r.Options.Key).Should().Equal("knowledge");
        definition.Context.Registrations.Single().Options.OnFailure.Should().Be(Prism.Agents.ContextProviderFailure.FailRun);
        definition.Tools.Select(t => t.Name).Should().Equal("knowledge_search", "knowledge_search_2");
    }

    [Fact]
    public async Task Memory_and_knowledge_build_in_the_plans_order_and_an_unknown_kind_is_refused()
    {
        var plane = KnowledgeRig.Plane();
        var definition = await Build(plane, KnowledgeRig.Agent("hr--memory", KnowledgeRig.Memory("read"), KnowledgeRig.Knowledge(), KnowledgeRig.Memory("both", "mem_two")));
        definition.Context.Registrations.Select(r => r.Options.Key).Should().Equal("memory", "knowledge", "memory-2");

        var odd = KnowledgeRig.Agent("hr--odd", new System.Text.Json.Nodes.JsonObject { ["kind"] = "memory", ["binding"] = "main" });
        await FluentActions.Awaiting(async () => await Build(plane, odd)).Should().ThrowAsync<AgentBuildException>()
            .Where(e => e.Error.Code == AgentPlanBuilderV1.UnsupportedPart);
    }

    [Fact]
    public async Task Two_builds_of_one_plan_hash_alike()
    {
        var plane = KnowledgeRig.Plane();
        var agent = KnowledgeRig.Agent("hr--hash", KnowledgeRig.Knowledge(mode: "both"), KnowledgeRig.Memory("read-write"));
        var first = await Build(plane, agent);
        var second = await Build(plane, agent);
        first.Context.Registrations.Select(r => r.Options).Should().Equal(second.Context.Registrations.Select(r => r.Options));
        first.Tools.Select(t => t.Name).Should().Equal(second.Tools.Select(t => t.Name));
    }

    [Fact]
    public async Task A_run_that_acts_for_no_one_retrieves_nothing_and_goes_on()
    {
        var plane = KnowledgeRig.Plane();
        var agent = KnowledgeRig.Agent("hr--anonymous", KnowledgeRig.Knowledge());
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("I cannot say.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?", user: null);

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Should().BeEmpty("retrieval runs as the run's user or app, never as Studio");
        run.Result.Sources.Should().BeEmpty();
    }

    [Fact]
    public void The_failure_modes_read_from_the_plan()
    {
        KnowledgeBinding.Mode("fail").Should().Be(KnowledgeFailureMode.Fail);
        KnowledgeBinding.Mode("say").Should().Be(KnowledgeFailureMode.Say);
        KnowledgeBinding.Mode("continue").Should().Be(KnowledgeFailureMode.Continue);
        KnowledgeBinding.Mode(null).Should().Be(KnowledgeFailureMode.Continue);
        KnowledgeRuntime.UserPrincipal(KnowledgeRig.Acme, "ana").Subject.Should().Be("user:ana");
        KnowledgeRuntime.Scope(["a", "b"], new RunIdentity(KnowledgeRuntime.UserPrincipal(KnowledgeRig.Acme, "user:ana"))).Should().Equal("a", "b");
        KnowledgeRuntime.Scope(["a", "b"], new RunIdentity(KnowledgeRuntime.UserPrincipal(KnowledgeRig.Acme, "user:ana")) { Datasets = ["b", "c"] }).Should().Equal("b");
        JsonSerializer.Serialize(new KnowledgeFound([], [])).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("4", 4)]
    [InlineData("50", 50)]
    public async Task The_tools_number_of_passages_is_read_however_the_model_writes_it(string topN, int? expected)
    {
        var plane = KnowledgeRig.Plane();
        var agent = KnowledgeRig.Agent("hr--counted", KnowledgeRig.Knowledge(mode: "tools"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent],
        [
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = "annual leave", ["top_n"] = JsonElement.Parse(topN) }),
            ScriptedResponse.WithText("Twenty-five days."),
        ]);

        await KnowledgeRig.AskAsync(host, agent, "How much leave?");

        plane.Retrievals.Should().ContainSingle().Which.Request.TopN.Should().Be(expected);
    }

    [Fact]
    public async Task The_tool_asks_for_a_question_and_finds_nothing_without_a_match()
    {
        var plane = KnowledgeRig.Plane();
        var agent = KnowledgeRig.Agent("hr--asking", KnowledgeRig.Knowledge(mode: "tools"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent],
        [
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = " ", ["top_n"] = 2L }, callId: "c1"),
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = "zebras" }, callId: "c2"),
            ScriptedResponse.WithText("Nothing about zebras."),
        ]);

        var run = await KnowledgeRig.AskAsync(host, agent, "Tell me about zebras.");

        run.Status.Should().Be(RunStatus.Completed);
        var seen = string.Join("\n", KnowledgeRig.Seen(host));
        seen.Should().Contain("Nothing in the documents answers this question.");
        plane.Retrievals.Should().ContainSingle("a call without a question is refused before Prism-RAG is asked");
        run.Result.Sources.Should().BeEmpty();
    }

    [Fact]
    public async Task A_provider_outside_a_run_or_without_a_question_retrieves_nothing()
    {
        var plane = KnowledgeRig.Plane();
        var runtime = new KnowledgeRuntime(plane, new InMemoryRunPassages(), Microsoft.Extensions.Logging.Abstractions.NullLogger<KnowledgeRuntime>.Instance);
        var provider = new KnowledgeContextProvider(runtime, new KnowledgeBinding("main", null, ["ds_handbook"], KnowledgeFailureMode.Continue), "knowledge");
        provider.StateKeys.Should().Equal("studio-knowledge");
        var agent = KnowledgeRig.Agent("hr--silent", KnowledgeRig.Knowledge());
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Hello.")]);

        var run = await host.RunAsync(new RunRequest
        {
            Agent = agent.Ref.Name,
            AgentVersion = agent.Ref.Version,
            Input = [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "   ")],
            User = new RunPrincipal(UserId.Parse("user:ana")),
        }, Ct);

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Should().BeEmpty();
        (await runtime.IdentityAsync(new Prism.Agents.Tenancy.TenantId("Not.A.Workspace"), null, null, Ct)).Should().BeNull();
        KnowledgeRuntime.Format(new KnowledgeFound([KnowledgeRig.Passage("c1", "Text.") with { Pages = [], DocumentName = null }],
            [new Prism.Agents.Knowledge.SourceReference(1, "ds", "doc_handbook", null, "c1", [], null, 0, null)])).Should().Contain("[1] doc_handbook\nText.");
    }

    [Fact]
    public async Task A_dataset_the_person_cannot_see_is_left_out_and_the_others_are_read_alone()
    {
        var hidden = new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "A dataset does not exist, or you cannot see it.") with
        {
            Details = new Dictionary<string, string> { ["component"] = "prism-rag", ["componentCode"] = "dataset.not_found" },
        });
        var plane = new RecordingPlane(KnowledgeRig.Plane()) { Refuse = r => r.Datasets.Contains("ds_finance") ? hidden : null };
        var agent = KnowledgeRig.Agent("hr--partial", KnowledgeRig.Knowledge(datasets: ["ds_handbook", "ds_finance"]));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Twenty-five days.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave and when are annual budgets approved?");

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Select(r => string.Join(",", r.Datasets)).Should().Equal("ds_handbook,ds_finance", "ds_handbook", "ds_finance");
        run.Result.Sources.Should().NotBeEmpty().And.OnlyContain(s => s.Dataset == "ds_handbook");
    }

    [Fact]
    public async Task A_template_prism_rag_cannot_find_is_an_outage_not_a_hidden_dataset()
    {
        var missing = new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "No such template.") with
        {
            Details = new Dictionary<string, string> { ["component"] = "prism-rag", ["componentCode"] = "template.not_found" },
        });
        var plane = new RecordingPlane(KnowledgeRig.Plane()) { Refuse = _ => missing };
        var agent = KnowledgeRig.Agent("hr--untemplated", KnowledgeRig.Knowledge(onFailure: "say", datasets: ["ds_handbook", "ds_finance"]));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("I could not consult the documents.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?");

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Should().ContainSingle();
        KnowledgeRig.Seen(host).Should().Contain(t => t.Contains(KnowledgeRuntime.SayUnavailable, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_context_nodes_need_a_context_plane_at_start()
    {
        var without = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        without.AddStudioContextNodes();
        await using (var services = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(without))
        {
            var validation = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<Microsoft.Extensions.Hosting.IHostedService>(services).Single();
            await FluentActions.Awaiting(() => validation.StartAsync(Ct)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*no context plane*");
        }

        var with = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IContextPlane>(with, KnowledgeRig.Plane());
        with.AddStudioContextNodes();
        await using (var services = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(with))
        {
            var validation = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<Microsoft.Extensions.Hosting.IHostedService>(services).Single();
            await validation.StartAsync(Ct);
            await validation.StopAsync(Ct);
            Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<IAgentPlanContributor>(services).Should().ContainSingle().Which.Should().BeOfType<ContextPlanContributor>();
        }
    }

    private static async Task<Prism.Agents.AgentDefinition> Build(IContextPlane plane, Artefacts.PublishedArtefact agent)
    {
        var runtime = new KnowledgeRuntime(plane, new InMemoryRunPassages(), Microsoft.Extensions.Logging.Abstractions.NullLogger<KnowledgeRuntime>.Instance);
        return await new AgentPlanBuilderV1([new ContextPlanContributor(runtime)]).BuildAsync(agent, Ct);
    }
}
