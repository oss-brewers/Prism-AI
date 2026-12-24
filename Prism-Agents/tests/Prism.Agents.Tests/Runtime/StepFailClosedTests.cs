using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>A step fails closed (design 04, sections 5.3 and 6; design 05, section 5.1): what the model's client throws, from beneath Prism Gateway
/// or from above it, ends the run failed with a code, and a response whose calls the framework will not invoke ends the run as its text says.
/// Neither leaves the run at <c>step.started</c> with the host repeating the step, nor <c>WaitAsync</c> waiting for an end that never comes
/// (STATUS.md, the records of WP-8.5 and WP-8.6).</summary>
[Trait("Category", "Component")]
public sealed class StepFailClosedTests
{
    [Fact]
    public async Task An_exception_from_a_decorator_above_the_gateway_ends_the_run_with_model_failed_and_does_not_repeat_the_call()
    {
        var decorator = new DecoratingGateway { Throw = () => new InvalidOperationException("the decorator broke") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();

        var outcome = (await rig.RunAsync(cursor, segment)).Last();

        var completion = Completion(outcome);
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.Unexpected));
        completion.Error.Message.Should().NotContain("the decorator broke", "what an unknown exception says is not given to the caller");
        completion.Error.Metadata.Should().ContainKey("exception").WhoseValue.Should().Be(nameof(InvalidOperationException));
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.EndReason, run.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.Unexpected));
        segment.Stored.Should().Equal("step.started", "run.failed");
        decorator.Calls.Should().Be(1);
    }

    [Fact]
    public async Task An_exception_from_a_decorator_above_the_gateway_ends_a_run_on_the_in_process_host_and_its_wait_completes()
    {
        var decorator = new DecoratingGateway { Throw = () => new InvalidOperationException("the decorator broke") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(decorator.Install), runHost: true);

        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var result = await handle.WaitAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.Unexpected));
        decorator.Calls.Should().Be(1, "a failed model call is not repeated by the host");
    }

    [Fact]
    public async Task An_exception_thrown_while_a_streamed_response_is_read_ends_the_run_with_model_failed()
    {
        var decorator = new DecoratingGateway { ThrowAfterFirstUpdate = () => new InvalidOperationException("the stream broke") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("a long answer that is streamed")], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor, streaming: true)).Last();

        var completion = Completion(outcome);
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.Unexpected));
        (await rig.RecordAsync(cursor)).EndReason.Should().Be(RunEndReason.ModelFailed);
    }

    [Fact]
    public async Task A_cancellation_nobody_asked_for_from_above_the_gateway_is_a_model_failure()
    {
        var decorator = new DecoratingGateway { Throw = () => new OperationCanceledException("cancelled") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        (Completion(outcome).Reason, Completion(outcome).Error!.Code).Should().Be((RunEndReason.ModelFailed, AgentErrorCodes.Unexpected),
            "a client's own time-out is a failed call; the caller's cancellation and the run's time limit are the stepper's (CancellationTests, RunEndReasonTests)");
    }

    [Fact]
    public async Task A_response_whose_calls_are_all_informational_and_that_has_text_is_the_final_answer()
    {
        var decorator = new DecoratingGateway { MarkCallsInformational = true };
        await using var rig = await RigAsync([ScriptedResponse.WithText("Order 42 left on Monday.") with
        {
            ToolCalls = [new FunctionCallContent("c1", "find_order", new Dictionary<string, object?> { ["number"] = "42" })],
        }], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();

        var outcome = (await rig.RunAsync(cursor, segment)).Last();

        var completion = Completion(outcome);
        (completion.Status, completion.Reason, completion.Output).Should().Be((RunStatus.Completed, RunEndReason.Completed, "Order 42 left on Monday."));
        rig.Find.Calls.Should().BeEmpty("a call marked informational is not invoked");
        (await rig.StepAsync(cursor, 0))!.Calls.Should().BeEmpty("a call the framework will not invoke is not a call of the step");
        (await rig.RecordAsync(cursor)).Status.Should().Be(RunStatus.Completed);
        segment.Stored.Should().EndWith("run.completed");
    }

    [Fact]
    public async Task A_response_whose_calls_are_all_informational_and_that_has_no_text_ends_the_run_with_model_bad_response()
    {
        var decorator = new DecoratingGateway { MarkCallsInformational = true };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("unused")],
            host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        var completion = Completion(outcome);
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.ModelBadResponse));
        rig.Find.Calls.Should().BeEmpty();
        rig.ModelCalls.Should().Be(1, "the run ends with the step, and the model is not asked again");
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.EndReason, run.Error!.Code, run.StepCount).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.ModelBadResponse, 1));
    }

    [Fact]
    public async Task A_response_whose_calls_are_all_informational_ends_a_run_on_the_in_process_host_and_its_wait_completes()
    {
        var decorator = new DecoratingGateway { MarkCallsInformational = true };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("unused")],
            host: h => h.WithServices(decorator.Install), runHost: true);

        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var result = await handle.WaitAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.ModelBadResponse));
    }

    [Fact]
    public async Task An_informational_call_beside_a_call_to_run_is_left_out_and_the_other_runs()
    {
        var decorator = new DecoratingGateway { MarkInformational = call => call.CallId == "c-info" };
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "41" }, "c-info"), ("find_order", new { number = "42" }, "c-run")),
            ScriptedSteps.Answer("Order 42 left on Monday."),
        ], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        Completion(outcome).Status.Should().Be(RunStatus.Completed);
        rig.Find.Calls.Should().ContainSingle();
        (await rig.StepAsync(cursor, 0))!.Calls.Select(c => c.CallId).Should().Equal("c-run");
        var history = await rig.HistoryAsync(cursor);
        history.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).Should().Equal(["c-run"],
            "a call that was never run and has no result is not kept, so that a later request sends no call without its result");
    }

    [Fact]
    public async Task A_step_with_an_informational_call_resumed_after_its_response_was_recorded_runs_no_call_and_ends_the_same_way()
    {
        var decorator = new DecoratingGateway { MarkInformational = call => call.CallId == "c-info" };
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "41" }, "c-info"), ("find_order", new { number = "42" }, "c-run")),
            ScriptedSteps.Answer("Order 42 left on Monday."),
        ], host: h => h.WithServices(decorator.Install));
        var cursor = await rig.StartAsync();
        var crashing = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };

        var crash = async () => await rig.Stepper(crashing).AdvanceAsync(cursor, new TestSegment(), Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        var outcome = (await rig.RunAsync(cursor, new TestSegment("instance-2"))).Last();

        Completion(outcome).Status.Should().Be(RunStatus.Completed);
        rig.Find.Calls.Select(c => c.Arguments["number"]?.ToString()).Should().Equal(["42"], "the replayed response runs the call of the step, and never the informational one");
        decorator.Calls.Should().Be(2, "the replayed step reaches no model");
    }
}

/// <summary>A decorator of <see cref="IModelGateway"/>, above Prism Gateway's pipeline, as a host or a test package puts one: its client can throw
/// what the gateway would never throw, or give the run a response whose calls are marked <see cref="FunctionCallContent.InformationalOnly"/>.</summary>
internal sealed class DecoratingGateway : IModelGateway
{
    private int _calls;

    public IModelGateway Inner { get; set; } = null!;

    public Func<Exception>? Throw { get; init; }

    public Func<Exception>? ThrowAfterFirstUpdate { get; init; }

    public bool MarkCallsInformational { get; init; }

    public Func<FunctionCallContent, bool>? MarkInformational { get; init; }

    public int Calls => Volatile.Read(ref _calls);

    public void Install(IServiceCollection services)
    {
        Inner = (IModelGateway)services.Last(d => d.ServiceType == typeof(IModelGateway)).ImplementationInstance!;
        services.AddSingleton<IModelGateway>(this);
    }

    public async ValueTask<IChatClient> GetChatClientAsync(ModelRequest request, CancellationToken ct) => new Client(this, await Inner.GetChatClientAsync(request, ct));

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRequest request, CancellationToken ct) =>
        Inner.GetEmbeddingGeneratorAsync(request, ct);

    public ValueTask<IReranker> GetRerankerAsync(ModelRequest request, CancellationToken ct) => Inner.GetRerankerAsync(request, ct);

    private bool Informational(FunctionCallContent call) => MarkCallsInformational || MarkInformational?.Invoke(call) == true;

    private void Mark(IEnumerable<AIContent> contents)
    {
        foreach (var call in contents.OfType<FunctionCallContent>().Where(Informational))
        {
            call.InformationalOnly = true;
        }
    }

    private sealed class Client(DecoratingGateway owner, IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref owner._calls);
            if (owner.Throw is { } fault)
            {
                throw fault();
            }

            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            foreach (var message in response.Messages)
            {
                owner.Mark(message.Contents);
            }

            if (owner.ThrowAfterFirstUpdate is { } late)
            {
                throw late();
            }

            return response;
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref owner._calls);
            if (owner.Throw is { } fault)
            {
                throw fault();
            }

            var first = true;
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                if (!first && owner.ThrowAfterFirstUpdate is { } late)
                {
                    throw late();
                }

                owner.Mark(update.Contents);
                yield return update;
                first = false;
            }

            if (owner.ThrowAfterFirstUpdate is { } atEnd)
            {
                throw atEnd();
            }
        }
    }
}
