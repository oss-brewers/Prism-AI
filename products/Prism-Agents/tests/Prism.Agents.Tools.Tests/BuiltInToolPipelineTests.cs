using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tools.Tests.ToolCalls;

namespace Prism.Agents.Tools.Tests;

/// <summary>WP-2.9, "done when": each built-in tool runs through the same pipeline as a host function (design 06, sections 2 and 10). An agent
/// that takes the built-in tools by name runs them in its steps: each call is screened, journalled with its verdict and its result, and its
/// result reaches the model in the next step; a call the screening refuses never reaches the tool, as for a host function.</summary>
[Trait("Category", "Component")]
public sealed class BuiltInToolPipelineTests
{
    [Fact]
    public async Task An_agent_runs_the_built_in_tools_through_the_tool_pipeline()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/guide", "The guide says 42.", "text/plain");
        var tools = BuiltInTools.Create(t => t.AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com")).AddFileTools());
        await using var host = await AgentTestHost.Create()
            .WithModel("helper",
                ScriptedSteps.ToolCall(BuiltInTools.HttpFetch, new { url = "https://docs.example.com/guide" }, "c1"),
                ScriptedSteps.ToolCall(BuiltInTools.FileWrite, new { name = "answer.txt", content = "42" }, "c2"),
                ScriptedSteps.ToolCall(BuiltInTools.FileList, new { }, "c3"),
                ScriptedSteps.Answer("The answer is 42, saved in answer.txt."))
            .WithServices(s => s.AddSingleton<IGuardedHttpClientFactory>(web))
            .WithAgent("assistant", a => a.WithInstructions("Answer from the guide.").UseModel("scripted/helper").AddTools(tools))
            .BuildAsync(Ct);

        var result = await host.Runner.RunAsync(new RunRequest { Agent = "assistant", Input = [new ChatMessage(ChatRole.User, "What does the guide say?")] }, Ct);

        result.Status.Should().Be(RunStatus.Completed);
        var journal = host.Services.GetRequiredService<IStepJournal>();
        var calls = new List<ToolCallView>();
        for (var step = 0; step < 3; step++)
        {
            calls.AddRange((await journal.ReadAsync(host.Tenant, result.Run, step, Ct)).Step!.Calls);
        }

        calls.Select(c => (c.Tool, c.Verdict, c.State, c.Origin)).Should().Equal(
            (BuiltInTools.HttpFetch, ToolVerdict.Allow, ToolCallState.Completed, ToolCallOrigin.Model),
            (BuiltInTools.FileWrite, ToolVerdict.Allow, ToolCallState.Completed, ToolCallOrigin.Model),
            (BuiltInTools.FileList, ToolVerdict.Allow, ToolCallState.Completed, ToolCallOrigin.Model));
        calls[0].Risk.Should().Be(ToolRisk.ReadOnly);
        calls[1].Risk.Should().Be(ToolRisk.StateChanging);
        calls[0].Result!.Value.GetRawText().Should().Contain("The guide says 42.");
        web.Requests.Should().ContainSingle().Which.ThroughGuard.Should().BeTrue();

        var files = await host.Services.GetRequiredService<IFileStore>().ListAsync(host.Tenant, new FileQuery { Run = result.Run }, Ct);
        files.Items.Should().ContainSingle().Which.Name.Should().Be("answer.txt");
        calls[2].Result!.Value.GetRawText().Should().Contain("answer.txt");
        host.Model("helper").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Should().ContainSingle().Which.Result!.ToString().Should().Contain("The guide says 42.", "the result reaches the model in the next step");
    }

    [Fact]
    public async Task A_built_in_tools_call_is_screened_like_a_host_functions_and_a_refused_one_never_runs()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/guide", "unused");
        var tools = BuiltInTools.Create(t => t.AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com")).AddFileWrite());
        await using var host = await AgentTestHost.Create()
            .WithModel("helper",
                ScriptedSteps.ToolCalls((BuiltInTools.HttpFetch, new { address = "https://docs.example.com/guide" }, "c1"), (BuiltInTools.FileWrite, new { name = "a.txt", content = "x" }, "c2")),
                ScriptedSteps.Answer("I could not."))
            .WithServices(s => s.AddSingleton<IGuardedHttpClientFactory>(web))
            .WithAgent("assistant", a => a.WithInstructions("Answer.").UseModel("scripted/helper").AddTools(tools).AddHook(new VetoWrites()))
            .BuildAsync(Ct);

        var result = await host.Runner.RunAsync(new RunRequest { Agent = "assistant", Input = [new ChatMessage(ChatRole.User, "Go.")] }, Ct);

        var calls = (await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, result.Run, 0, Ct)).Step!.Calls;
        calls.Select(c => (c.Tool, c.Verdict, c.State)).Should().Equal(
            (BuiltInTools.HttpFetch, ToolVerdict.Deny, ToolCallState.Denied),
            (BuiltInTools.FileWrite, ToolVerdict.Deny, ToolCallState.Denied));
        calls[0].VerdictReason.Should().Contain(AgentErrorCodes.ToolArgumentsInvalid, "the schema of the built-in tool is checked as a host function's is");
        calls[1].VerdictReason.Should().Contain("no writing today", "a before-call hook sees and vetoes a built-in tool's call");
        web.Requests.Should().BeEmpty();
        (await host.Services.GetRequiredService<IFileStore>().ListAsync(host.Tenant, new FileQuery { Run = result.Run }, Ct)).Items.Should().BeEmpty();
    }

    private sealed class VetoWrites : IToolCallHook
    {
        public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct) =>
            ValueTask.FromResult(context.Tool == BuiltInTools.FileWrite ? HookDecision<ToolCallEdit>.Veto("no writing today") : HookDecision<ToolCallEdit>.Continue);

        public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ToolResultEdit>.Continue);
    }
}
