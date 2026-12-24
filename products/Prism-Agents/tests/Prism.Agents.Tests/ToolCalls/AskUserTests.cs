using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.9: the built-in <c>ask_user</c> (design 06, section 10; design 08, section 4.6; HIL-4). A call of it is screened like any other,
/// and its verdict is "needs input", with the question and the schema of the answer; it never executes. The round trip, in which the run waits
/// and the answer becomes the result, is WP-4.10's.</summary>
[Trait("Category", "Component")]
public sealed class AskUserTests
{
    private static readonly JsonElement Question = JsonElement.Parse("""{"question":"Which order do you mean?","answer_schema":{"type":"object","properties":{"number":{"type":"string"}}}}""");

    [Fact]
    public async Task Calling_ask_user_yields_NeedsInput_with_the_question()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(RuntimeTools.AskUser()));

        var (verdict, _) = await ScreenAsync(rig, RuntimeTools.AskUserName, Question);

        var input = verdict.Should().BeOfType<ToolVerdict.NeedsInput>().Subject.Request;
        input.Question.Should().Be("Which order do you mean?");
        JsonElement.DeepEquals(input.AnswerSchema!.Value, Question.GetProperty("answer_schema")).Should().BeTrue();
    }

    [Fact]
    public async Task A_question_with_no_schema_asks_for_free_text()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(RuntimeTools.AskUser()));

        var (verdict, _) = await ScreenAsync(rig, RuntimeTools.AskUserName, JsonElement.Parse("""{"question":"Is it urgent?"}"""));

        verdict.Should().Be(new ToolVerdict.NeedsInput(new InputRequestSpec("Is it urgent?")));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"question":42}""")]
    [InlineData("""{"question":"   "}""")]
    public async Task A_call_without_a_question_is_invalid_and_asks_nothing(string arguments)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(RuntimeTools.AskUser()));

        var (verdict, _) = await ScreenAsync(rig, RuntimeTools.AskUserName, JsonElement.Parse(arguments));

        verdict.Should().BeOfType<ToolVerdict.Invalid>();
    }

    [Fact]
    public async Task Ask_user_is_judged_by_the_stages_before_it_like_any_call()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(RuntimeTools.AskUser()));
        rig.Seams().Guardrails.Add(new StubStage("no questions", c => c.Tool == RuntimeTools.AskUserName ? new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "No questions now.") : ToolVerdict.Allow.Unchanged));

        var (verdict, _) = await ScreenAsync(rig, RuntimeTools.AskUserName, Question);

        verdict.Should().Be(new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "No questions now."));
    }

    [Fact]
    public async Task A_host_tool_that_is_only_named_ask_user_is_not_taken_for_the_built_in()
    {
        var mine = new FakeTool(RuntimeTools.AskUserName, "My own tool.", JsonElement.Parse("""{"type":"object","properties":{"question":{"type":"string"}}}""")).Returns("answered by my tool");
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(mine, ToolRisk.ReadOnly), h => h.WithTool(mine));

        var (verdict, _) = await ScreenAsync(rig, RuntimeTools.AskUserName, JsonElement.Parse("""{"question":"Which order do you mean?"}"""));

        verdict.Should().BeOfType<ToolVerdict.Allow>();
    }

    [Fact]
    public async Task An_ask_user_call_in_a_run_never_executes_it_waits_and_the_answer_is_its_result()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall(RuntimeTools.AskUserName, new { question = "Which order?" }, "c1"), ScriptedSteps.Answer("Order 42, then.")],
            a => a.AddTool(RuntimeTools.AskUser()));
        var cursor = await rig.StartAsync();

        // WP-4.10: the call waits as a question to the user, under its request id, with the question.
        var wait = (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Wait>().Subject;
        var request = wait.Requests.Should().ContainSingle().Subject;
        (request.RequestId, request.Kind, request.Question, request.AnswerSchema).Should().Be(($"{cursor.Run}/0/c1", PendingRequestKind.Input, "Which order?", null));
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Tool, call.Verdict, call.State, call.Risk, call.ApprovalRef).Should().Be((RuntimeTools.AskUserName, StoredVerdict.Input, ToolCallState.Proposed, ToolRisk.ReadOnly, request.RequestId));
        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Wait>("a step entered again with no answer waits again");

        var answered = new TestSegment { Answers = [new RequestAnswer(request.RequestId, null, JsonElement.Parse("\"42\""), "cust-1", DateTimeOffset.UnixEpoch)] };
        (await rig.RunAsync(cursor, answered)).Last().Should().BeOfType<StepOutcome.Finished>();

        call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Result!.Value.GetString()).Should().Be((ToolCallState.Completed, "42"));
        (await rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Should().ContainSingle()
            .Which.Result!.ToString().Should().Contain("42", "the model reads the answer as the tool's result");
    }

    [Fact]
    public async Task Ask_user_is_never_executed_even_when_invoked()
    {
        var call = async () => await RuntimeTools.AskUser().InvokeAsync(new(), Ct);

        (await call.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("never executed");
    }

    private static async Task<(ToolVerdict Verdict, JsonElement Arguments)> ScreenAsync(Rig rig, string tool, JsonElement arguments)
    {
        var cursor = await rig.StartAsync();
        var run = await rig.RecordAsync(cursor);
        var agent = (await rig.Host.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, cursor.Tenant, Ct))!.Definition;
        var seams = rig.Seams();
        var screener = new ToolCallScreener(seams.Stages(), seams.StageTimeout, TimeProvider.System, NullLogger.Instance);
        return await screener.ScreenAsync(new ToolScreeningCall
        {
            Run = run,
            Agent = agent,
            Step = 0,
            CallId = "c1",
            Tool = tool,
            Binding = agent.Tools.FirstOrDefault(t => t.Name == tool),
            ModelArguments = arguments,
            Arguments = arguments,
            Services = rig.Host.Services,
        }, Ct);
    }
}
