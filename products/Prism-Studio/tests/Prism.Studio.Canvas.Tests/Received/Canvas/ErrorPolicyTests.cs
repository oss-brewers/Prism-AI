using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Tests.Canvas;

[Trait("Category", "Unit")]
public sealed class ErrorPolicyExecutorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // Runs the work under the policy, moving the fake clock on while it waits.
    private static async Task<ErrorPolicyOutcome> RunAsync(ErrorPolicy policy, FakeTimeProvider time, Func<int, NodeResult> work)
    {
        var task = new ErrorPolicyExecutor(policy, time).ExecuteAsync((attempt, _) => new ValueTask<NodeResult>(work(attempt)), Cancellation).AsTask();
        while (!task.IsCompleted)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Yield();
        }

        return await task;
    }

    [Fact]
    public async Task Retries_with_the_delay__then_succeeds()
    {
        var time = new FakeTimeProvider();
        var started = time.GetUtcNow();
        var attempts = new List<(int Attempt, DateTimeOffset At)>();

        var outcome = await RunAsync(new ErrorPolicy(Retries: 2, Delay: TimeSpan.FromSeconds(1)), time, attempt =>
        {
            attempts.Add((attempt, time.GetUtcNow()));
            return attempt < 3 ? throw new InvalidOperationException("flaky") : NodeResult.WithOutputs(new { ok = true });
        });

        outcome.Handled.Should().BeFalse();
        outcome.Attempts.Should().Be(3);
        outcome.Result.Outputs!.Value.GetProperty("ok").GetBoolean().Should().BeTrue();
        attempts.Select(entry => entry.Attempt).Should().Equal(1, 2, 3);
        (attempts[1].At - attempts[0].At).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        (attempts[2].At - started).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Retries_exhausted__fail_with_the_last_failure()
    {
        var time = new FakeTimeProvider();
        var count = 0;

        var act = async () => await RunAsync(new ErrorPolicy(Retries: 2), time, attempt =>
        {
            count++;
            throw new InvalidOperationException($"failure {attempt}");
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("failure 3");
        count.Should().Be(3);
    }

    [Fact]
    public async Task The_default_action__writes_the_default_outputs_on_the_default_port()
    {
        var outcome = await RunAsync(new ErrorPolicy(Retries: 1, Action: ErrorAction.Default, DefaultOutputs: J.Of(new { content = "Sorry, try later." })), new FakeTimeProvider(), _ => throw new InvalidOperationException("down"));

        outcome.Handled.Should().BeTrue();
        outcome.Attempts.Should().Be(2);
        outcome.Result.Port.Should().Be(CanvasEdge.DefaultPort);
        outcome.Result.Outputs!.Value.GetProperty("content").GetString().Should().Be("Sorry, try later.");
        outcome.Error!.Message.Should().Be("down");
    }

    [Fact]
    public async Task The_branch_action__takes_the_error_port_with_the_error_as_output()
    {
        var outcome = await RunAsync(new ErrorPolicy(Action: ErrorAction.Branch), new FakeTimeProvider(), _ => throw new TemplateException(TemplateException.OutputLimitCode, "too long"));

        outcome.Result.Port.Should().Be(ErrorPolicy.ErrorPort);
        var error = outcome.Result.Outputs!.Value.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be(TemplateException.OutputLimitCode);
        error.GetProperty("message").GetString().Should().Be("too long");
        error.GetProperty("attempts").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_cancellation_or_a_run_limit__is_neither_retried_nor_handled()
    {
        var policy = new ErrorPolicy(Retries: 3, Action: ErrorAction.Branch);
        var limited = 0;

        var cancelled = async () => await RunAsync(policy, new FakeTimeProvider(), _ => throw new OperationCanceledException());
        var limit = async () => await RunAsync(policy, new FakeTimeProvider(), _ =>
        {
            limited++;
            throw new RunLimitExceededException(RunLimits.StepLimitCode, "too many steps");
        });

        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        await limit.Should().ThrowAsync<RunLimitExceededException>();
        limited.Should().Be(1);
    }

    [Fact]
    public void A_policy__reads_from_the_configuration()
    {
        var policy = ErrorPolicy.FromConfig(J.Parse("""{"url":"x","onError":{"retries":2,"delayMs":250,"action":"branch"}}"""));
        var fallback = ErrorPolicy.FromConfig(J.Parse("""{"onError":{"action":"default","default":{"content":"n/a"}}}"""));

        policy.Should().Be(new ErrorPolicy(2, TimeSpan.FromMilliseconds(250), ErrorAction.Branch));
        fallback.Action.Should().Be(ErrorAction.Default);
        fallback.DefaultOutputs!.Value.GetProperty("content").GetString().Should().Be("n/a");
        ErrorPolicy.FromConfig(J.Parse("""{"url":"x"}""")).Should().Be(ErrorPolicy.None);
        ErrorPolicy.FromConfig(J.Parse("""{"onError":null}""")).Should().Be(ErrorPolicy.None);
        ErrorPolicy.FromConfig(J.Parse("[]")).Should().Be(ErrorPolicy.None);
    }

    [Theory]
    [InlineData("""{"retries":11}""", "retries")]
    [InlineData("""{"retries":-1}""", "retries")]
    [InlineData("""{"retries":"two"}""", "retries")]
    [InlineData("""{"delayMs":-5}""", "delay")]
    [InlineData("""{"delayMs":300001}""", "delay")]
    [InlineData("""{"action":"retry"}""", "action")]
    [InlineData("""{"action":1}""", "action")]
    [InlineData("""{"default":"text"}""", "default outputs")]
    [InlineData("""{"when":"always"}""", "no property 'when'")]
    [InlineData("""[]""", "is an object")]
    public void A_malformed_policy__is_reported(string json, string fault)
    {
        ErrorPolicy.Check(J.Parse(json)).Should().ContainSingle().Which.Should().Contain(fault);
        var act = () => ErrorPolicy.FromConfig(J.Parse($$"""{"onError":{{json}}}"""));
        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void The_configuration_without_its_policy__is_what_the_schema_and_the_node_see()
    {
        ErrorPolicy.WithoutPolicy(J.Parse("""{"url":"x","onError":{"action":"branch"}}""")).GetRawText().Should().Be("""{"url":"x"}""");
        var plain = J.Parse("""{"url":"x"}""");
        ErrorPolicy.WithoutPolicy(plain).GetRawText().Should().Be(plain.GetRawText());
    }
}

[Trait("Category", "Unit")]
public sealed class NodeErrorPolicyTests
{
    private readonly StubLog _log = new();

    private CompiledWorkflow Compile(CanvasDocument document, TimeProvider? time = null) =>
        new CanvasCompiler(Stubs.Catalog(_log, time)).Compile(document, WorkspaceId.New(), new EmptyServices());

    [Fact]
    public async Task A_failing_node_with_a_branch_policy__routes_to_its_error_branch_with_the_error_as_output()
    {
        var compiled = Compile(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"fail":true,"message":"the order API is down","onError":{"action":"branch"}}},{"id":"ok","type":"message"},{"id":"apology","type":"message","config":{"outputs":{"said":"Sorry: {{call.error.message}}"}}}""",
            """{"from":"begin","to":"call"},{"from":"call","to":"ok"},{"from":"call","port":"error","to":"apology"}"""));

        var events = await Stubs.RunAsync(compiled);

        Stubs.Completed(events).Should().Equal("begin:default", "call:error", "apology:default");
        events.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Handled.Should().BeTrue();
        _log.Inputs["apology"].GetProperty("outputs").GetProperty("said").GetString().Should().Be("Sorry: the order API is down");
    }

    [Fact]
    public async Task A_node_that_fails_then_succeeds_on_retry__continues_on_its_default_port()
    {
        var compiled = Compile(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"flaky","type":"message","config":{"failTimes":2,"onError":{"retries":2}}},{"id":"next","type":"message"}""",
            """{"from":"begin","to":"flaky"},{"from":"flaky","to":"next"}"""));

        var events = await Stubs.RunAsync(compiled);

        Stubs.Completed(events).Should().Equal("begin:default", "flaky:default", "next:default");
        _log.Attempts["flaky"].Should().Be(3);
        events.OfType<NodeFailedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_default_policy__writes_its_outputs_for_the_nodes_after_it()
    {
        var compiled = Compile(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"fail":true,"onError":{"action":"default","default":{"content":"fallback"}}}},{"id":"next","type":"message","config":{"outputs":{"got":"{{call.content}}"}}}""",
            """{"from":"begin","to":"call"},{"from":"call","to":"next"}"""));

        var events = await Stubs.RunAsync(compiled);

        Stubs.Completed(events).Should().Equal("begin:default", "call:default", "next:default");
        _log.Inputs["next"].GetProperty("outputs").GetProperty("got").GetString().Should().Be("fallback");
    }

    [Fact]
    public async Task A_failing_node_without_a_policy__fails_the_run()
    {
        var compiled = Compile(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"fail":true}},{"id":"next","type":"message"}""",
            """{"from":"begin","to":"call"},{"from":"call","to":"next"}"""));

        var events = await Stubs.RunAsync(compiled);

        events.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Should().Match<NodeFailedEvent>(failed => !failed.Handled && failed.Code == RunLimits.NodeFailedCode);
        _log.Calls.Should().NotContain("next");
    }

    [Fact]
    public async Task An_input_that_cannot_be_resolved__fails_the_node_with_the_input_code()
    {
        var compiled = new CanvasCompiler(Stubs.Catalog(_log)).CompileForRun(
            Stubs.Agent("""{"environment":[{"key":"KEY"}]}""", """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"auth":"{{env.KEY}}"}}""", """{"from":"begin","to":"call"}"""),
            WorkspaceId.New(),
            new EmptyServices(),
            new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty));

        var events = await Stubs.RunForRunAsync(compiled, J.Of(new { }));

        events.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Code.Should().Be(RunLimits.InputFailedCode);
    }

    [Fact]
    public void The_code_of_each_failure__is_stable()
    {
        NodeExecutor.CodeOf(new RunLimitExceededException(RunLimits.TimeLimitCode, "x")).Should().Be(RunLimits.TimeLimitCode);
        NodeExecutor.CodeOf(new NodeFailedException("tool.denied", "x")).Should().Be("tool.denied");
        NodeExecutor.CodeOf(new PrismRag.Abstractions.Errors.TransientPortException("x")).Should().Be(RunLimits.TransientFailureCode);
        NodeExecutor.CodeOf(new TemplateException(TemplateException.SyntaxCode, "x")).Should().Be(TemplateException.SyntaxCode);
        NodeExecutor.CodeOf(new VariableNotFoundException("env", "KEY")).Should().Be(RunLimits.InputFailedCode);
        NodeExecutor.CodeOf(new InvalidOperationException()).Should().Be(RunLimits.NodeFailedCode);
        NodeResult.WithOutputs(J.Of(new { a = 1 })).Outputs!.Value.GetProperty("a").GetInt32().Should().Be(1);
        JsonSerializer.Serialize(NodeResult.WithOutputs(new { a = 1 }).Outputs).Should().Be("""{"a":1}""");
    }

    [Fact]
    public void A_database_failure_that_may_pass__is_transient__however_it_is_wrapped__and_one_that_may_not_is_not()
    {
        // EF Core's execution strategy wraps the provider's failure (D-R1-35: a document in flight during an upgrade).
        var wrapped = new InvalidOperationException("An exception has been raised that is likely due to a transient failure.", new Npgsql.NpgsqlException("Exception while reading from stream", new TimeoutException()));

        NodeExecutor.CodeOf(wrapped).Should().Be(RunLimits.TransientFailureCode);
        NodeExecutor.CodeOf(new Npgsql.NpgsqlException("x", new System.IO.IOException())).Should().Be(RunLimits.TransientFailureCode);
        NodeExecutor.CodeOf(new InvalidOperationException("x", new PrismRag.Abstractions.Errors.TransientPortException("x"))).Should().Be(RunLimits.TransientFailureCode);
        NodeExecutor.CodeOf(new Npgsql.NpgsqlException("x")).Should().Be(RunLimits.NodeFailedCode);
        NodeExecutor.CodeOf(new InvalidOperationException("x", new ArgumentException("y"))).Should().Be(RunLimits.NodeFailedCode);
    }
}
