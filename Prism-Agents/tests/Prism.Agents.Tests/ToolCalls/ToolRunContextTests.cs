using System.Reflection;
using Prism.Agents.Hosting;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.1: a tool learns who it runs for from its context alone (design 04, section 5.7; TOOL-7, SEC-6): the tenant, the run, the
/// step, the call and the user of its own call, bound by the pipeline into the call's arguments and never held by a static or an
/// async-local.</summary>
[Trait("Category", "Component")]
public sealed class ToolRunContextTests
{
    [Fact]
    public async Task A_tool_receives_the_tenant_run_step_call_and_user_of_its_call()
    {
        var probe = new ContextProbe();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("whoami", null, "c1"), ScriptedSteps.Answer("You are Ana.")],
            a => a.AddTool(probe.Function, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync(new RunPrincipal(new UserId("ana")));

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        var context = probe.Contexts.Should().ContainSingle().Which;
        var run = await rig.RecordAsync(cursor);
        (context.Tenant, context.Run, context.Session, context.Agent, context.Step, context.CallId, context.Attempt, context.DryRun)
            .Should().Be((rig.Host.Tenant, cursor.Run, run.Session, "support", 0, "c1", 1, false));
        context.User!.Id.Should().Be(new UserId("ana"));
        context.IdempotencyKey.Should().Be($"{cursor.Run}:0:c1");
        context.Services.Should().NotBeNull();
        context.Logger.Should().NotBeNull();
        (await rig.ResultTextAsync(cursor, "c1")).Should().Contain($"{cursor.Run}/0/c1");
    }

    [Fact]
    public async Task Two_concurrent_runs_each_receive_their_own()
    {
        var probe = new ContextProbe { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), GateCount = 2 };
        await using var rig = await RigAsync(
            [ScriptedSteps.ToolCall("whoami", null, "c1"), ScriptedSteps.ToolCall("whoami", null, "c2"), ScriptedSteps.Answer("Done."), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(probe.Function, ToolRisk.ReadOnly));
        var ana = await rig.StartAsync(new RunPrincipal(new UserId("ana")));
        var ben = await rig.StartAsync(new RunPrincipal(new UserId("ben")));

        // Each run waits in its tool until both are in it, so the two calls are in flight at once.
        await Task.WhenAll(rig.RunAsync(ana), rig.RunAsync(ben));

        probe.Contexts.Should().HaveCount(2);
        var byRun = probe.Contexts.ToDictionary(c => c.Run);
        byRun.Keys.Should().BeEquivalentTo([ana.Run, ben.Run]);
        byRun[ana.Run].User!.Id.Should().Be(new UserId("ana"));
        byRun[ben.Run].User!.Id.Should().Be(new UserId("ben"));
        byRun[ana.Run].CallId.Should().NotBe(byRun[ben.Run].CallId);
        foreach (var context in probe.Contexts)
        {
            var step = await rig.StepAsync(RunCursor.Start(context.Tenant, context.Run), 0);
            step!.Calls.Single().CallId.Should().Be(context.CallId, "each run's tool saw its own call");
        }
    }

    [Fact]
    public void The_context_is_not_reachable_from_a_static_or_an_async_local()
    {
        var holders = new[] { typeof(ToolContext).Assembly, typeof(ToolFunctions).Assembly }
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => Holds(f.FieldType))
            .Select(f => $"{f.DeclaringType}.{f.Name}");

        holders.Should().BeEmpty("a tool learns its call from the parameter the pipeline binds, never from ambient state");
        Holds(typeof(AsyncLocal<ToolContext>)).Should().BeTrue("the rule recognises an async-local holder");
    }

    private static bool Holds(Type type) =>
        type == typeof(ToolContext) || (type.IsGenericType && type.GetGenericArguments().Any(Holds)) || (type.IsArray && Holds(type.GetElementType()!));
}
