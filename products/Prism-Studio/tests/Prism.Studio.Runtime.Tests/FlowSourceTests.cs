using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;

namespace Prism.Studio.Runtime.Tests;

/// <summary>Flow plans and artefacts for the flow source's tests.</summary>
internal static class Flows
{
    public const string Name = "support--intake";

    public static FlowPlan Plumbing { get; } = new()
    {
        Name = Name,
        Version = "1.0.0",
        DocumentHash = new string('a', 64),
        Graph = new FlowPlanGraph(
            [
                new FlowPlanNode("begin", "begin", "1") { Config = JsonElement.Parse("""{"mode":"task"}""") },
                new FlowPlanNode("greet", "text", "1") { Config = JsonElement.Parse("""{"operation":"merge","text":"Hello {{sys.query}}"}""") },
                new FlowPlanNode("say", "message", "1") { Config = JsonElement.Parse("""{"text":"{{greet.text}}"}""") },
            ],
            [new CanvasEdge("begin", "greet"), new CanvasEdge("greet", "say")]),
    };

    public static PublishedArtefact Artefact(FlowPlan plan, string version = "1.0.0", string schema = FlowPlan.Schema)
    {
        var bytes = FlowPlanWriter.Write(plan with { Version = version });
        return new PublishedArtefact(Plans.Acme, new ArtefactRef(ArtefactKind.Workflow, plan.Name, version))
        {
            Schema = schema,
            Content = bytes,
            ContentHash = Canvas.Canonical.Hash(System.Text.Json.Nodes.JsonNode.Parse(bytes)),
        };
    }
}

/// <summary>T7.2: the workflow source answers null for what is not Studio's to build and lets the store's failure through; a body's version reads
/// its flow's artefact; a transient node failure retries the instance and every other is a dead stop; a thousand lookups of one version read it once.</summary>
[Trait("Category", "Unit")]
public sealed class StudioWorkflowSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (StudioWorkflowSource Source, MemoryReader Reader) Source(params PublishedArtefact[] artefacts)
    {
        var reader = new MemoryReader(artefacts);
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IServiceProvider>(sp => sp);
        var provider = services.BuildServiceProvider();
        var builders = new FlowPlanBuilders([new FlowPlanBuilderV1(provider.GetRequiredService<FlowWiring>(), provider)]);
        return (new StudioWorkflowSource(reader, builders, new FlowPlanCache()), reader);
    }

    [Fact]
    public async Task What_is_not_studio_s_to_build_is_null()
    {
        var (source, _) = Source(Flows.Artefact(Flows.Plumbing), Flows.Artefact(Flows.Plumbing, "2.0.0", "prism.studio/flow/9"));

        (await source.FindAsync(new WorkflowLookup(Flows.Name, null, "acme"), Ct)).Should().BeNull("a lookup names a version");
        (await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "Not A Workspace!"), Ct)).Should().BeNull();
        (await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", null), Ct)).Should().BeNull();
        (await source.FindAsync(new WorkflowLookup("Bad Name", "1.0.0", "acme"), Ct)).Should().BeNull();
        (await source.FindAsync(new WorkflowLookup(Flows.Name, "9.9.9", "acme"), Ct)).Should().BeNull("an unknown artefact");
        (await source.FindAsync(new WorkflowLookup(Flows.Name, "2.0.0", "acme"), Ct)).Should().BeNull("a schema this runtime cannot build");
    }

    [Fact]
    public async Task A_published_flow_is_found_for_its_workspace_and_a_body_s_version_reads_its_flow_s_artefact()
    {
        var (source, _) = Source(Flows.Artefact(Flows.Plumbing));

        var found = await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "acme"), Ct);
        var body = await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0:each", "acme"), Ct);

        found!.TenantId.Should().Be("acme");
        found.Definition.Name.Should().Be(Flows.Name);
        found.Definition.Version.Should().Be("1.0.0");
        found.Definition.ContextType.Should().Be<JsonElement>();
        body!.Definition.Version.Should().Be("1.0.0:each", "a source returns the version it was asked for");
    }

    [Fact]
    public async Task The_store_s_failure_is_an_exception_and_never_a_null()
    {
        var (source, reader) = Source(Flows.Artefact(Flows.Plumbing));
        reader.Failure = new TimeoutException("The database did not answer.");

        var act = async () => await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "acme"), Ct);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public void A_transient_node_failure_retries_the_instance_and_every_other_is_a_dead_stop()
    {
        FlowFailures.Classify(WorkflowFailure.Create("text:greet", new TransientPortException("later"))).Should().Be(FailureDisposition.Retry);
        FlowFailures.Classify(WorkflowFailure.Create("text:greet", new InvalidOperationException("x", new NodeFailedException(RunLimits.TransientFailureCode, "y"))))
            .Should().Be(FailureDisposition.Retry, "however the failure is wrapped");
        FlowFailures.Classify(WorkflowFailure.Create("text:greet", new NodeFailedException("node.failed", "no"))).Should().Be(FailureDisposition.DeadStop);
        FlowFailures.Classify(WorkflowFailure.Create("text:greet", new RunLimitExceededException(RunLimits.StepLimitCode, "over"))).Should().Be(FailureDisposition.DeadStop);
    }

    [Fact]
    public async Task A_thousand_lookups_of_one_version_read_its_artefact_once_and_its_plan_once()
    {
        var reader = new MemoryReader(Flows.Artefact(Flows.Plumbing));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => reader));
        await using var provider = services.BuildServiceProvider();
        var source = provider.GetServices<IWorkflowDefinitionSource>().OfType<StudioWorkflowSource>().Single();

        for (var i = 0; i < 1000; i++)
        {
            (await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "acme"), Ct)).Should().NotBeNull();
        }

        reader.Reads.Should().Be(1);
        provider.GetRequiredService<FlowPlanCache>().Count.Should().Be(1);
    }
}

/// <summary>T7.2: every golden flow plan of T6.2 wires, the node types a later package completes stood in for; each node type's attachment is the
/// table's; on Prism AI Workflow's build context, plumbing is a node no tenant can gate.</summary>
[Trait("Category", "Unit")]
public sealed class FlowWiringTests
{
    private static readonly NodeCatalogue Catalogue = NodeCatalogue.From([BuiltInNodes.Instance]);

    private sealed class StandIn(string typeId) : IWorkflowNodeFactory
    {
        public string TypeId => typeId;

        public Executor CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Pass(context.ExecutorId, node, context.Services);

        private sealed class Pass(string id, NodeDefinition node, IServiceProvider services) : NodeExecutor(id, node, services)
        {
            protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) => new(NodeResult.Default);
        }
    }

    private static NodeFactories WithStandIns()
    {
        var services = new ServiceCollection().AddStudioNodes().BuildServiceProvider();
        var real = services.GetServices<IWorkflowNodeFactory>().ToList();
        var missing = new[] { "agent", "http-request", "approval", "tool", "model" }.Where(t => real.All(f => f.TypeId != t)).Select(t => (IWorkflowNodeFactory)new StandIn(t));
        return new NodeFactories([.. real, .. missing], services.GetServices<IContainerNodeCompiler>(), Catalogue);
    }

    public static TheoryData<string> Goldens => ["flow-loop", "flow-triage", "flow-webhook"];

    [Theory]
    [MemberData(nameof(Goldens))]
    public void Each_golden_flow_plan_wires(string name)
    {
        var plan = FlowPlanReader.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases", name + ".plan.json")));

        var compiled = new FlowWiring(WithStandIns()).Wire(plan, plan.Version, Plans.Acme, new ServiceCollection().BuildServiceProvider(), run: null);

        compiled.Workflow.Should().NotBeNull();
        compiled.NodeMap.Keys.Should().Contain(plan.Graph.Nodes.Select(n => n.Id));
    }

    public static TheoryData<string, NodeAttachment> Table => new()
    {
        { "begin", NodeAttachment.Plumbing }, { "switch", NodeAttachment.Plumbing }, { "text", NodeAttachment.Plumbing },
        { "variable-assigner", NodeAttachment.Plumbing }, { "variable-aggregator", NodeAttachment.Plumbing }, { "data-operations", NodeAttachment.Plumbing },
        { "list-operations", NodeAttachment.Plumbing }, { "loop", NodeAttachment.Plumbing }, { "iteration", NodeAttachment.Plumbing }, { "parallel", NodeAttachment.Plumbing },
        { "approval", NodeAttachment.Gate },
        { "message", NodeAttachment.Work }, { "agent", NodeAttachment.Work }, { "model", NodeAttachment.Work }, { "categorize", NodeAttachment.Work },
        { "tool", NodeAttachment.Work }, { "http-request", NodeAttachment.Work }, { "code", NodeAttachment.Work }, { "retrieval", NodeAttachment.Work },
        { "answer", NodeAttachment.Work }, { "memory-read", NodeAttachment.Work }, { "memory-write", NodeAttachment.Work }, { "document-generator", NodeAttachment.Work },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Each_node_type_joins_the_host_as_the_table_says(string type, NodeAttachment attachment) =>
        NodeAttachments.Of(type).Should().Be(attachment);

    [Fact]
    public void Every_flow_node_type_has_an_attachment_in_the_table()
    {
        var types = Catalogue.Of(CanvasKind.Flow).Select(d => d.TypeId).ToList();
        types.Should().NotBeEmpty();
        types.Should().OnlyContain(t => Enum.IsDefined(NodeAttachments.Of(t)));
    }

    [Fact]
    public void On_prism_ai_workflow_s_build_context_plumbing_is_a_node_no_tenant_can_gate_and_work_is_one_it_can()
    {
        var context = new WorkflowBuildContext("instance-1", "acme", Flows.Name, "1.0.0", 1, null, (executor, _) => (ExecutorBinding)(Executor)executor);
        var services = new ServiceCollection().AddStudioNodes().BuildServiceProvider();

        services.GetRequiredService<FlowWiring>().Wire(Flows.Plumbing, "1.0.0", Plans.Acme, services, run: null, new HostAttacher(context));

        var nodes = context.Nodes.ToDictionary(n => n.ExecutorId, StringComparer.Ordinal);
        nodes["begin:begin"].Configurable.Should().BeFalse("a tenant's gate policy cannot be put on begin");
        nodes["text:greet"].Configurable.Should().BeFalse();
        nodes["message:say"].Configurable.Should().BeTrue("a step that does work can carry a tenant's gate");
    }
}

/// <summary>T7.2, runtime: on Prism AI Workflow with its in-memory stores, a flow that exists only as a published artefact runs to its end, its run
/// being the instance's idempotency key.</summary>
[Trait("Category", "Runtime")]
public sealed class FlowRuntimeTests
{
    [Fact]
    public async Task A_plan_of_plumbing_nodes_runs_to_its_end_on_prism_ai_workflow()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddWorkflowHost().AddBackgroundServices();
        builder.Services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(Flows.Artefact(Flows.Plumbing))));
        using var host = builder.Build();
        await host.StartAsync(ct);
        try
        {
            var launcher = host.Services.GetRequiredService<IInstanceLauncher>();
            var started = await launcher.StartAsync(Flows.Name, "1.0.0", new StartInstanceRequest { Context = JsonSerializer.SerializeToElement(new { query = "Dana" }) },
                "acme", "run_flow_1", ct);
            started.IsSuccess.Should().BeTrue(started.Kind.ToString());

            var done = await launcher.WaitForTerminalAsync(started.Instance!.InstanceId, TimeSpan.FromSeconds(30), ct);

            done!.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
            done.IdempotencyKey.Should().Be("run_flow_1");
        }
        finally
        {
            await host.StopAsync(ct);
        }
    }
}
