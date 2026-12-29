using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using static Prism.Studio.Nodes.Context.Tests.FlowRig;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>The tool source <c>context</c> (T10.6; L05, section 7): the retrieval tool of a context layer for a flow's tool node, read as the run's user
/// or its app within its scope, never as Studio; and the registration of the flow's context nodes.</summary>
[Trait("Category", "Unit")]
public sealed class ContextToolSourceTests
{
    private static ToolPlan Tool(params string[] datasets) => new("context/handbook", "sha256:1")
    {
        Source = new ToolSourcePlan(ContextToolSource.SourceKind)
        {
            Settings = JsonSerializer.SerializeToElement(new { binding = "main", retrieval = Pinned, datasets = datasets.Length == 0 ? ["ds_handbook", "ds_finance"] : datasets }),
        },
        Descriptor = new ToolDescriptorPlan
        {
            Name = "search_handbook",
            Description = "Searches the handbook.",
            ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{"question":{"type":"string"},"top_n":{"type":"integer"}},"required":["question"]}"""),
            Risk = "ReadOnly",
        },
    };

    private static AIFunctionArguments Arguments(object values) =>
        new(JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal));

    [Fact]
    public async Task The_tool_retrieves_as_the_runs_app_within_its_scope_and_numbers_what_it_found()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane, identities: new FixedIdentities(new RunIdentity(new Principal(KnowledgeRig.Acme, "app:helpdesk", PrincipalKind.App)) { Datasets = ["ds_handbook"] }));
        var source = services.GetServices<IToolSource>().OfType<ContextToolSource>().Single();
        var activation = new ToolActivation(KnowledgeRig.Acme, services) { Run = new RunId("run_tool") };

        var function = await source.CreateAsync(Tool(), activation, KnowledgeRig.Ct);
        var result = (JsonElement)(await function.InvokeAsync(Arguments(new { question = "annual leave and annual budgets", top_n = 99 }), KnowledgeRig.Ct))!;

        (function.Name, function.Description).Should().Be(("search_handbook", "Searches the handbook."));
        var (by, request) = plane.Retrievals.Should().ContainSingle().Subject;
        by.Subject.Should().Be("app:helpdesk");
        request.Datasets.Should().Equal("ds_handbook");
        (request.Template, request.TopN).Should().Be((Pinned, 50));
        result.GetProperty("passages").EnumerateArray().Select(p => p.GetProperty("number").GetInt32()).Should().Equal(1, 2);
        result.GetProperty("passages")[0].GetProperty("document").GetString().Should().Be("Handbook.pdf");
        result.GetProperty("instruction").GetString().Should().Be(KnowledgeRuntime.CitationInstruction);
    }

    [Fact]
    public async Task The_tool_reads_nothing_without_a_question_or_for_no_one_and_says_when_nothing_answers()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);
        var source = new ContextToolSource(services.GetRequiredService<KnowledgeRuntime>());
        var anonymous = await source.CreateAsync(Tool(), new ToolActivation(KnowledgeRig.Acme, services), KnowledgeRig.Ct);
        await using var app = Services(plane, identities: new FixedIdentities(new RunIdentity(new Principal(KnowledgeRig.Acme, "app:helpdesk", PrincipalKind.App)) { Datasets = ["ds_other"] }));
        var outside = await new ContextToolSource(app.GetRequiredService<KnowledgeRuntime>()).CreateAsync(Tool(), new ToolActivation(KnowledgeRig.Acme, app) { Run = new RunId("r") }, KnowledgeRig.Ct);

        await FluentActions.Awaiting(async () => await anonymous.InvokeAsync(Arguments(new { question = " " }), KnowledgeRig.Ct)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(async () => await anonymous.InvokeAsync(Arguments(new { question = "annual leave" }), KnowledgeRig.Ct)).Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*never as Studio*");
        var none = (JsonElement)(await outside.InvokeAsync(Arguments(new { question = "annual leave" }), KnowledgeRig.Ct))!;
        none.GetProperty("passages").GetArrayLength().Should().Be(0);
        none.GetProperty("instruction").GetString().Should().Be("Nothing in the documents answers this question.");
        plane.Retrievals.Should().BeEmpty();
    }

    [Fact]
    public async Task The_tool_takes_arguments_as_the_pipeline_gives_them()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane, identities: new FixedIdentities(new RunIdentity(new Principal(KnowledgeRig.Acme, "app:helpdesk", PrincipalKind.App))));
        var source = services.GetServices<IToolSource>().OfType<ContextToolSource>().Single();
        var function = await source.CreateAsync(Tool("ds_handbook"), new ToolActivation(KnowledgeRig.Acme, services) { Run = new RunId("run_tool") }, KnowledgeRig.Ct);

        await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["question"] = "annual leave", ["top_n"] = 3 }), KnowledgeRig.Ct);
        await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["question"] = "annual leave", ["top_n"] = 7L }), KnowledgeRig.Ct);
        await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["question"] = "annual leave", ["top_n"] = "many" }), KnowledgeRig.Ct);
        await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["question"] = "annual leave" }), KnowledgeRig.Ct);
        await FluentActions.Awaiting(async () => await function.InvokeAsync(new AIFunctionArguments(), KnowledgeRig.Ct)).Should().ThrowAsync<ArgumentException>();

        plane.Retrievals.Select(r => r.Request.TopN).Should().Equal(3, 7, null, null);
        plane.Retrievals.Should().OnlyContain(r => r.Request.Datasets.SequenceEqual(new[] { "ds_handbook" }), "an app without a scope reads the layer's datasets");
    }

    [Fact]
    public async Task A_registration_names_its_binding_and_datasets_and_its_test_asks_the_binding()
    {
        var plane = KnowledgeRig.Plane();
        await using var services = Services(plane);
        var source = services.GetServices<IToolSource>().OfType<ContextToolSource>().Single();
        var bare = Tool() with { Source = new ToolSourcePlan("context") { Settings = JsonSerializer.SerializeToElement(new { }) } };

        source.Check(Tool()).Should().BeEmpty();
        source.Check(bare).Should().HaveCount(2);
        source.SettingsSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().Equal("binding", "datasets");
        (await source.TestAsync(Tool(), new ToolActivation(KnowledgeRig.Acme, services), KnowledgeRig.Ct)).Succeeded.Should().BeTrue();
        var elsewhere = await source.TestAsync(Tool() with { Source = new ToolSourcePlan("context") { Settings = JsonSerializer.SerializeToElement(new { binding = "other" }) } },
            new ToolActivation(KnowledgeRig.Acme, services), KnowledgeRig.Ct);
        elsewhere.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task The_context_nodes_register_the_flows_types_and_the_tool_source_once()
    {
        var collection = new ServiceCollection();
        collection.AddSingleton<IContextPlane>(KnowledgeRig.Plane());
        collection.AddStudioContextNodes();
        collection.AddStudioContextNodes();
        await using var services = collection.BuildServiceProvider();

        services.GetServices<IWorkflowNodeFactory>().Select(f => f.TypeId).Should().BeEquivalentTo("retrieval", "answer", "memory-read", "memory-write");
        services.GetServices<IToolSource>().Select(s => s.Kind).Should().Equal("context");
    }
}
