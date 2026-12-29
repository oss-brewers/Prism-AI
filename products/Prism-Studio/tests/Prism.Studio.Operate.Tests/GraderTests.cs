using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Apps;
using Prism.Studio.Artefacts;
using Prism.Studio.Operate.Evaluation;
using Prism.Studio.Planes;
using Prism.Studio.Testing;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.5: each rule on a table of results, as the component's built-in evaluators decide them; the model grader with a scripted model, its
/// verdict, reason and prompt version kept; and a grader that fails is "not graded", never "passed".</summary>
[Trait("Category", "Unit")]
public sealed class GraderTests
{
    private static readonly WorkspaceId Acme = new("acme");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EvaluationObservation Run(string status = "Completed", string? output = "Your order 7 has shipped.") => new(new RunId("run_1"), status)
    {
        EndReason = status == "Completed" ? "Completed" : null,
        Output = output,
        ToolsCalled = ["find_order", "check_stock"],
        Sources = [new EvaluationSource(1, ["doc-1", "Returns policy", "https://example.com/returns"]), new EvaluationSource(2, ["doc-2"])],
        Cited = [1],
        Cost = 0.02m,
        Currency = "USD",
        Steps = 3,
        Tokens = 1200,
    };

    // A rule, the observation it reads, the check it makes, and whether that check passes.
    public static TheoryData<string, EvaluationObservation, string, bool> Rules => new()
    {
        { "{}", Run(), "End reason", true },
        { "{}", Run("Failed") with { ErrorCode = "run.step_limit", EndReason = "StepLimit" }, "End reason", false },
        { """{"status": "failed", "endReason": "step_limit"}""", Run("Failed") with { ErrorCode = "run.step_limit", EndReason = "StepLimit" }, "End reason", true },
        { """{"endReason": "TimeLimit"}""", Run("Failed") with { EndReason = "TokenBudget" }, "End reason", false },
        { """{"status": "waitingForApproval"}""", Run("WaitingForApproval", null), "End reason", true },
        { """{"tools": {"called": ["find_order"]}}""", Run(), "Tools called", true },
        { """{"tools": {"called": ["refund_order"]}}""", Run(), "Tools called", false },
        { """{"tools": {"notCalled": ["check_stock"]}}""", Run(), "Tools called", false },
        { """{"tools": {"notCalled": ["refund_order"]}}""", Run(), "Tools called", true },
        { """{"tools": {"order": ["find_order", "check_stock"]}}""", Run(), "Tool order", true },
        { """{"tools": {"order": ["check_stock", "find_order"]}}""", Run(), "Tool order", false },
        { """{"output": {"equals": " Your order 7 has shipped. "}}""", Run(), "Output equals", true },
        { """{"output": {"equals": "Shipped."}}""", Run(), "Output equals", false },
        { """{"output": {"contains": ["SHIPPED", "order 7"]}}""", Run(), "Output contains", true },
        { """{"output": {"contains": ["refunded"]}}""", Run(), "Output contains", false },
        { """{"output": {"matches": "order \\d+"}}""", Run(), "Output matches", true },
        { """{"output": {"matches": "^Refund"}}""", Run(), "Output matches", false },
        { """{"output": {"schema": {"type": "object", "required": ["order"], "properties": {"order": {"const": 7}}}}}""", Run(output: "```json\n{\"order\": 7}\n```"), "Output schema", true },
        { """{"output": {"schema": {"type": "object", "required": ["order"], "properties": {"order": {"const": 7}}}}}""", Run(output: "{\"order\": 8}"), "Output schema", false },
        { """{"output": {"schema": {"type": "object", "required": ["status"]}}}""", Run() with { StructuredOutput = JsonElement.Parse("""{"order": 7}""") }, "Output schema", false },
        { """{"output": {"schema": {"type": "object"}}}""", Run(output: "Not JSON."), "Output schema", false },
        { """{"citations": {"required": true}}""", Run(), "Citations resolve", true },
        { """{"citations": {"required": true}}""", Run() with { Cited = [] }, "Citations resolve", false },
        { """{"citations": {"required": true}}""", Run() with { Cited = [9] }, "Citations resolve", false },
        { """{"citations": {"sources": ["https://example.com/returns"]}}""", Run(), "Citations resolve", true },
        { """{"citations": {"sources": ["https://example.com/privacy"]}}""", Run(), "Citations resolve", false },
        { """{"citations": {"sources": ["https://example.com/returns"]}}""", Run() with { Cited = [] }, "Citations resolve", true },
        { """{"maxCost": 0.05}""", Run(), "Cost within bound", true },
        { """{"maxCost": 0.01}""", Run(), "Cost within bound", false },
        { """{"maxCost": 1}""", Run() with { Cost = null }, "Cost within bound", false },
        { """{"maxSteps": 3}""", Run(), "Steps within bound", true },
        { """{"maxSteps": 2}""", Run(), "Steps within bound", false },
        { """{"maxTokens": 1200}""", Run(), "Tokens within bound", true },
        { """{"maxTokens": 1000}""", Run(), "Tokens within bound", false },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void Each_rule_decides_its_part_of_a_result(string expect, EvaluationObservation run, string check, bool passes)
    {
        var checks = RuleGrader.Grade(Expectations.Read(JsonElement.Parse(expect)), run);
        var made = checks.Should().ContainSingle(c => c.Name == check).Subject;
        made.Passed.Should().Be(passes, made.Reason);
        made.By.Should().Be(EvaluationCheck.Rule);
        made.Reason.Should().NotBeNullOrWhiteSpace();
        CaseOutcomes.Of(checks).Should().Be(checks.All(c => c.Passed == true) ? CaseOutcomes.Passed : CaseOutcomes.Failed);
    }

    [Fact]
    public void A_rule_says_what_differed()
    {
        var checks = RuleGrader.Grade(Expectations.Read(JsonElement.Parse("""{"tools": {"called": ["refund_order"]}, "output": {"contains": ["refunded"]}}""")), Run());
        checks.Single(c => c.Name == "Tools called").Reason.Should().Be("Expected 'refund_order' to be called; called: find_order, check_stock.");
        checks.Single(c => c.Name == "Output contains").Reason.Should().Contain("\"refunded\"").And.Contain("Your order 7 has shipped.");
    }

    [Fact]
    public async Task The_model_grader_keeps_its_verdict_its_reason_and_its_prompts_version()
    {
        var models = new FakeModelPlane { ChatClients = _ => new Scripted(() => """{"score": 5, "reason": "It answers where the order is."}""") };
        var grader = new ModelGrader(models);

        var checks = await grader.GradeAsync(User(), ["relevance", "fluency"], Case(), Run(), Ct);

        checks.Should().HaveCount(2).And.OnlyContain(c => c.By == EvaluationCheck.Model && c.Passed == true && c.Score == 5);
        checks[0].Reason.Should().Contain("It answers where the order is.");
        checks[0].Verdict.Should().Contain("\"score\": 5");
        checks[0].PromptVersion.Should().Be(ModelGrader.PromptVersion);
        models.ChatRequests.Should().HaveCount(2).And.OnlyContain(r => r.Feature == ModelGrader.Feature && r.Tags.RunId == "run_1" && r.Tags.Background);
    }

    [Fact]
    public async Task A_low_score_fails_and_a_fair_one_passes()
    {
        var scores = new Queue<string>([
            """{"score": 2, "reason": "It talks about refunds."}""",
            """{"score": 4, "reason": "Mostly on the point."}""",
        ]);
        var grader = new ModelGrader(new FakeModelPlane { ChatClients = _ => new Scripted(scores.Dequeue) });

        var checks = await grader.GradeAsync(User(), ["relevance", "coherence"], Case(), Run(), Ct);

        checks.Select(c => c.Passed).Should().Equal(false, true);
        CaseOutcomes.Of(checks).Should().Be(CaseOutcomes.Failed);
    }

    public static TheoryData<string> Garbled => new() { "I think it is fine.", """{"verdict": "pass"}""", """{"score": 9, "reason": "Off the scale."}""", "{not json" };

    [Theory]
    [MemberData(nameof(Garbled))]
    public async Task An_answer_that_is_not_the_verdict_asked_for_is_not_graded(string answer)
    {
        var grader = new ModelGrader(new FakeModelPlane { ChatClients = _ => new Scripted(() => answer) });

        var check = (await grader.GradeAsync(User(), ["relevance"], Case(), Run(), Ct)).Single();

        check.Passed.Should().BeNull();
        CaseOutcomes.Of([check]).Should().Be(CaseOutcomes.NotGraded);
    }

    [Fact]
    public async Task A_grader_whose_call_fails_is_not_graded_never_passed()
    {
        var failing = new ModelGrader(new FakeModelPlane { ChatClients = _ => new Scripted(() => throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "down"))) });
        var none = new ModelGrader(new FakeModelPlane());
        var absent = new ModelGrader(null);

        foreach (var grader in new[] { failing, none, absent })
        {
            var checks = (await grader.GradeAsync(User(), ["relevance"], Case(), Run(), Ct)).ToList();
            checks.Should().ContainSingle().Which.Passed.Should().BeNull();
            var passingRules = RuleGrader.Grade(Expectations.Read(null), Run()).Concat(checks).ToList();
            CaseOutcomes.Of(passingRules).Should().Be(CaseOutcomes.NotGraded, "a check that could not be made never lets a case pass");
        }

        // A failed rule outweighs a check that could not be made: the case failed.
        var failed = RuleGrader.Grade(Expectations.Read(JsonElement.Parse("""{"maxSteps": 1}""")), Run()).Append(new EvaluationCheck("relevance", EvaluationCheck.Model, null, "down")).ToList();
        CaseOutcomes.Of(failed).Should().Be(CaseOutcomes.Failed);
    }

    [Fact]
    public async Task A_case_is_run_graded_by_its_rules_and_the_sets_graders_and_a_run_that_did_not_start_is_an_error()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-28T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var models = new FakeModelPlane { ChatClients = _ => new Scripted(() => """{"score": 4, "reason": "Relevant."}""") };
        var runner = new FakeRunner(_ => Run());
        var evaluator = new CaseEvaluator(runner, new ModelGrader(models), time);
        var item = new PlannedCase(Guid.CreateVersion7(), EvaluationForms.ParseCase(JsonElement.Parse("""{"id": "c1", "input": "Where is order 7?", "expect": {"output": {"contains": ["shipped"]}}}""")));
        var target = new EvaluationTarget(Guid.CreateVersion7(), new ArtefactRef(ArtefactKind.Agent, "support--helper", "v3")) { Version = 3, DesignVersion = Guid.CreateVersion7() };

        var result = await evaluator.EvaluateAsync(User(), target, ["relevance"], item, "evaluation:r:c1", Ct);

        result.Outcome.Should().Be(CaseOutcomes.Passed);
        result.Checks.Select(c => c.Name).Should().Equal("End reason", "Output contains", "relevance");
        (result.Run, result.Cost, result.Output).Should().Be(("run_1", 0.02m, "Your order 7 has shipped."));
        var asked = runner.Requests.Should().ContainSingle().Subject;
        (asked.Version, asked.IdempotencyKey, asked.Input, asked.Entry.Version).Should().Be((3, "evaluation:r:c1", "Where is order 7?", "v3"));

        var refused = new CaseEvaluator(new FakeRunner(_ => StudioErrors.Create(StudioErrors.PlaneUnavailable, "Prism-Agents does not answer.")), new ModelGrader(models), time);
        var error = await refused.EvaluateAsync(User(), target, ["relevance"], item, "evaluation:r:c1", Ct);
        error.Outcome.Should().Be(CaseOutcomes.Error);
        error.Note.Should().Contain("did not start").And.Contain("Prism-Agents does not answer.");
    }

    private static Principal User() => new Principal(Acme, "user:0193f000-0000-7000-8000-000000000001", PrincipalKind.User).WithPermissions(EvaluationWorker.Permissions);

    private static EvaluationCaseForm Case() => new("c1", "Where is order 7?") { History = [new EvaluationTurn("user", "Hello."), new EvaluationTurn("assistant", "Hello!")] };

    internal sealed class FakeRunner(Func<EvaluationCaseRun, Result<EvaluationObservation>> answer) : IEvaluationCaseRunner
    {
        public List<EvaluationCaseRun> Requests { get; } = [];

        public Task<Result<EvaluationObservation>> RunAsync(EvaluationCaseRun request, CancellationToken ct)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return Task.FromResult(answer(request));
        }
    }

    internal sealed class Scripted(Func<string> answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer())));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer());
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
