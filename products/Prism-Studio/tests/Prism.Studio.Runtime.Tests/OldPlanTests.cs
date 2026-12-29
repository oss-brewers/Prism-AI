using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T12.5, <c>OldPlanTests</c> (design 09, section 5.2): a plan written by each released version that had a plan schema still builds and
/// runs on this runtime pack. The plans are in <c>tests/fixtures/plans/released/&lt;version&gt;/&lt;schema&gt;/</c> as that version wrote them; no
/// pre-release of Studio published plans, so 1.0's are the first. An agent plan runs in Prism-Agents with a scripted model, a flow plan on Prism AI
/// Workflow with its in-memory stores. Every plan schema the runtime pack builds has released plans to run.</summary>
[Trait("Category", "Runtime")]
public sealed class OldPlanTests
{
    private static string Released => Path.Combine(AppContext.BaseDirectory, "fixtures", "plans", "released");

    public static TheoryData<string> AgentPlans() => [.. Files("agent")];

    public static TheoryData<string> FlowPlans() => [.. Files("flow")];

    private static IEnumerable<string> Files(string schema) =>
        Directory.EnumerateDirectories(Released).SelectMany(v => Directory.EnumerateFiles(Path.Combine(v, schema), "*.json"))
            .Select(f => Path.GetRelativePath(Released, f).Replace('\\', '/')).Order(StringComparer.Ordinal);

    [Fact]
    public void Every_plan_schema_the_runtime_builds_has_released_plans()
    {
        foreach (var (schema, folder) in new[] { (AgentPlan.Schema, "agent"), (FlowPlan.Schema, "flow") })
        {
            Files(folder).Should().NotBeEmpty($"{schema} is built by the runtime pack, and the plans its versions wrote are kept");
            foreach (var file in Files(folder))
            {
                JsonNode.Parse(File.ReadAllBytes(Path.Combine(Released, file)))!["plan"]?.GetValue<string>().Should().Be(schema, file);
            }
        }
    }

    [Theory]
    [MemberData(nameof(AgentPlans))]
    public async Task A_released_agent_plan_builds_and_runs(string file)
    {
        var ct = TestContext.Current.CancellationToken;
        var plan = JsonNode.Parse(File.ReadAllBytes(Path.Combine(Released, file)))!.AsObject();

        // What a deployment supplies in place of the plan's own: the model is the scripted one and a guardrail one the runtime pack has.
        plan["model"]!["target"] = "scripted/chat";
        foreach (var guardrail in plan["guardrails"]?.AsArray() ?? [])
        {
            guardrail!["id"] = "pii.mask";
        }

        var artefact = Plans.Artefact(plan);
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithText("It shipped yesterday."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Where is my order?")] }, ct);

        run.Output.Should().Be("It shipped yesterday.", file);
    }

    [Theory]
    [MemberData(nameof(FlowPlans))]
    public async Task A_released_flow_plan_builds_and_runs_to_its_end(string file)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = File.ReadAllBytes(Path.Combine(Released, file));
        var plan = FlowPlanReader.Read(bytes);
        var artefact = new PublishedArtefact(Plans.Acme, new ArtefactRef(ArtefactKind.Workflow, plan.Name, plan.Version))
        {
            Schema = plan.Plan,
            Content = bytes,
            ContentHash = Canvas.Canonical.Hash(JsonNode.Parse(bytes)),
        };
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddWorkflowHost().AddBackgroundServices();
        builder.Services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact)));
        using var host = builder.Build();
        await host.StartAsync(ct);
        try
        {
            var launcher = host.Services.GetRequiredService<IInstanceLauncher>();
            var started = await launcher.StartAsync(plan.Name, plan.Version, new StartInstanceRequest { Context = JsonSerializer.SerializeToElement(new { query = "Dana" }) },
                "acme", "run_old_" + Path.GetFileNameWithoutExtension(file), ct);
            started.IsSuccess.Should().BeTrue(started.Kind.ToString());
            var done = await launcher.WaitForTerminalAsync(started.Instance!.InstanceId, TimeSpan.FromSeconds(30), ct);
            done!.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
        }
        finally
        {
            await host.StopAsync(ct);
        }
    }
}
