using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: what one step writes and in which order (design 02, section 6; design 04, section 5.3), that it calls the model once, where
/// its cursor points after it, and that the stepper keeps nothing between two calls.</summary>
[Trait("Category", "Component")]
public sealed class StepExecutionTests
{
    [Fact]
    public async Task Each_write_T0_to_T5_happens_in_order()
    {
        await using var rig = await RigAsync(
            [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var journal = new RecordingJournal(rig.Journal);

        // T0: admission wrote the run, its session and its input before any step.
        var cursor = await rig.StartAsync();
        (await rig.RecordAsync(cursor)).NextStep.Should().Be(0);
        (await rig.HistoryAsync(cursor)).Should().ContainSingle().Which.Role.Should().Be(ChatRole.User);

        var wait = (StepOutcome.Wait)await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);
        var answer = new RequestAnswer(wait.Requests[0].RequestId, ApprovalOutcome.Approve("lead-1"), null, "lead-1", rig.Host.Time.GetUtcNow());
        var next = (StepOutcome.Continue)await rig.Stepper(journal).AdvanceAsync(wait.Resume, new TestSegment { Answers = [answer] }, Ct);
        await rig.Stepper(journal).AdvanceAsync(next.Next, new TestSegment(), Ct);

        journal.Writes.Should().Equal("T1:0", "T2:0", "T3:0:c1", "T4:0:c1", "T5:0", "T1:1", "T5:1");
    }

    [Fact]
    public async Task A_read_only_call_is_not_marked_started_and_its_result_carries_the_audit_record()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var journal = new RecordingJournal(rig.Journal);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, journal: journal);

        journal.Writes.Should().Equal("T1:0", "T4:0:c1", "T5:0", "T1:1", "T5:1");
        var audit = new List<AuditRecord>();
        await foreach (var record in rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(cursor.Tenant, new AuditRange(), Ct))
        {
            audit.Add(record);
        }

        audit.Should().ContainSingle(a => a.Action == "tool.call").Which.Should().Match<AuditRecord>(a =>
            a.TargetId == "find_order" && a.Outcome == "succeeded" && a.Run == cursor.Run && a.Details["call_id"] == "c1" && a.Details["attempt"] == "1");
    }

    [Fact]
    public async Task Exactly_one_model_call_is_made_for_a_step_that_is_not_replayed()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        rig.ModelCalls.Should().Be(1);
        rig.Model.Requests.Should().ContainSingle();
        rig.Gateway.Requests.Single().Use.Tags!.Step.Should().Be(0);
    }

    [Fact]
    public async Task The_cursor_after_a_step_points_at_the_next()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().Be(new StepOutcome.Continue(new RunCursor(cursor.Run, cursor.Tenant, 1, RunCursor.CurrentFormatVersion)));
        (await rig.RecordAsync(cursor)).NextStep.Should().Be(1);
    }

    [Fact]
    public async Task The_stepper_keeps_no_state_between_two_calls()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCall("find_order", new { number = "1" }, "a1"),
            ScriptedSteps.ToolCall("find_order", new { number = "2" }, "b1"),
            ScriptedSteps.Answer("Run A is done."),
            ScriptedSteps.Answer("Run B is done."),
        ]);
        var a = await rig.StartAsync("About order 1?");
        var b = await rig.StartAsync("About order 2?");
        var stepper = rig.Stepper();
        var segment = new TestSegment();

        // One instance advances two runs, interleaved: each step reads only what the stores hold for its own run.
        var a1 = (StepOutcome.Continue)await stepper.AdvanceAsync(a, segment, Ct);
        var b1 = (StepOutcome.Continue)await stepper.AdvanceAsync(b, segment, Ct);
        var a2 = await stepper.AdvanceAsync(a1.Next, segment, Ct);
        var b2 = await stepper.AdvanceAsync(b1.Next, segment, Ct);

        ((StepOutcome.Finished)a2).Completion.Output.Should().Be("Run A is done.");
        ((StepOutcome.Finished)b2).Completion.Output.Should().Be("Run B is done.");
        (await rig.HistoryAsync(a)).Select(m => m.Text).Should().Contain("About order 1?").And.NotContain("About order 2?");
        (await rig.HistoryAsync(b)).SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().CallId.Should().Be("b1");
        Type[] dependencies = [typeof(IServiceProvider), typeof(IStepJournal), typeof(ISessionStore), typeof(ITenantStore), typeof(IAgentCatalog), typeof(TimeProvider), typeof(bool)];
        typeof(Prism.Agents.Runtime.RunStepper).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .Should().OnlyContain(f => dependencies.Contains(f.FieldType), "the stepper holds its dependencies and its mode, and nothing of a run");
    }

    [Fact]
    public async Task A_run_that_has_ended_is_not_advanced_and_reports_how_it_ended()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        var again = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var beyond = await rig.Stepper().AdvanceAsync(cursor.Next(), new TestSegment(), Ct);

        again.Should().BeOfType<StepOutcome.Finished>().Which.Completion.Should().BeEquivalentTo(new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = "Done." });
        beyond.Should().BeOfType<StepOutcome.Finished>();
        rig.ModelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_step_of_a_suspended_tenant_is_suspended_before_anything_runs()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();
        await rig.Host.Services.GetRequiredService<ITenantStore>().SetStatusAsync(cursor.Tenant, TenantStatus.Suspended, Ct);

        var outcome = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().Be(new StepOutcome.Suspend(cursor, AgentErrorCodes.TenantSuspended));
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_run_whose_version_is_gone_finishes_with_AgentVersionUnavailable()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();
        var catalog = Substitute.For<IAgentCatalog>();
        catalog.FindAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<Tenancy.TenantId>(), Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult<AgentDescriptor?>(null));
        var stepper = new Prism.Agents.Runtime.RunStepper(rig.Host.Services, rig.Journal, rig.Host.Services.GetRequiredService<ISessionStore>(),
            rig.Host.Services.GetRequiredService<ITenantStore>(), catalog, rig.Host.Time);

        var outcome = await stepper.AdvanceAsync(cursor, new TestSegment(), Ct);

        var completion = outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion;
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.AgentVersionUnavailable, AgentErrorCodes.AgentVersionUnavailable));
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_failed_model_call_finishes_the_run_with_its_reason_and_commits_nothing()
    {
        await using var rig = await RigAsync([ScriptedResponse.Failing(new ModelUnavailableException("503", ModelRef.Parse("scripted/helper"), null, null)) with { Repeat = true }],
            host: h => h.WithModelGateway(g => g.WithSetting("Retry:MaxAttempts", "1")));
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        var completion = outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion;
        (completion.Status, completion.Reason).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed));
        completion.Error!.Code.Should().Be(AgentErrorCodes.ModelUnavailable);
        (await rig.StepAsync(cursor, 0)).Should().BeNull("no response was recorded");
        (await rig.RecordAsync(cursor)).NextStep.Should().Be(0, "the end is the host's projection to write: the step has nothing to commit");
    }

    [Fact]
    public async Task A_cursor_ahead_of_the_run_or_of_an_unknown_format_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        var ahead = () => rig.Stepper().AdvanceAsync(cursor with { Step = 3 }, new TestSegment(), Ct).AsTask();
        var newer = () => rig.Stepper().AdvanceAsync(cursor with { FormatVersion = 2 }, new TestSegment(), Ct).AsTask();
        var none = () => rig.Stepper().AdvanceAsync(cursor with { FormatVersion = 0 }, new TestSegment(), Ct).AsTask();
        var negative = () => rig.Stepper().AdvanceAsync(cursor with { Step = -1 }, new TestSegment(), Ct).AsTask();
        var unknown = () => rig.Stepper().AdvanceAsync(cursor with { Tenant = new Tenancy.TenantId("other") }, new TestSegment(), Ct).AsTask();
        var noCursor = () => rig.Stepper().AdvanceAsync(null!, new TestSegment(), Ct).AsTask();
        var noSegment = () => rig.Stepper().AdvanceAsync(cursor, null!, Ct).AsTask();

        (await ahead.Should().ThrowAsync<AgentException>()).Which.Error.Should().Match<AgentError>(e =>
            e.Code == AgentErrorCodes.CheckpointCorrupt && e.Message == $"The run '{cursor.Run}' is at step 0; the cursor's step 3 is out of sequence.");
        (await newer.Should().ThrowAsync<AgentException>()).Which.Error.Should().Match<AgentError>(e =>
            e.Code == AgentErrorCodes.CheckpointUnsupported && e.Message == "The cursor's format 2 is not one this release reads (1 to 1).");
        (await none.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.CheckpointUnsupported);
        await negative.Should().ThrowAsync<ArgumentOutOfRangeException>();
        await unknown.Should().ThrowAsync<InvalidOperationException>().WithMessage($"The tenant 'other' has no run '{cursor.Run}'.");
        await noCursor.Should().ThrowAsync<ArgumentNullException>();
        await noSegment.Should().ThrowAsync<ArgumentNullException>();
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_tool_that_fails_is_recorded_as_failed_and_the_model_is_told_without_the_exceptions_message()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Sorry.")]);
        rig.Find.Fails(new InvalidOperationException("connection string Server=db;Password=secret"));
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
        var told = (await rig.HistoryAsync(cursor))[2].Contents.OfType<FunctionResultContent>().Single().Result!.ToString();
        told.Should().StartWith("The tool failed.").And.NotContain("secret");
    }

    [Fact]
    public async Task The_parameters_of_the_agent_reach_the_model_call()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")], a => a.WithParameters(p => p with { Temperature = 0.2f, MaxOutputTokens = 300 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Model.Requests.Single().Streaming.Should().BeFalse("the whole path calls the model whole");
        var options = rig.Model.Requests.Single().Options!;
        (options.Temperature, options.MaxOutputTokens, options.Instructions).Should().Be((0.2f, 300, "You resolve order problems."));
        options.Tools!.Select(t => t.Name).Should().Equal("find_order", "refund_order", "close_account");
    }

    [Fact]
    public async Task An_approved_call_runs_with_the_arguments_the_approver_edited()
    {
        await using var rig = await RigAsync(
            [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();
        var wait = (StepOutcome.Wait)await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        var edited = ApprovalOutcome.ApproveWithEdit("lead-1", JsonElement.Parse("""{"number":"43"}"""), "the customer meant 43");
        await rig.RunAsync(wait.Resume, new TestSegment { Answers = [new RequestAnswer(wait.Requests[0].RequestId, edited, null, "lead-1", rig.Host.Time.GetUtcNow())] });

        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("43");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Decision, call.DecidedBy, call.State).Should().Be((ToolDecisionKind.Approved, "lead-1", ToolCallState.Completed));
    }

    [Fact]
    public async Task An_expired_decision_refuses_the_call()
    {
        await using var rig = await RigAsync(
            [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("No decision came.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();
        var wait = (StepOutcome.Wait)await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        var expired = new ApprovalOutcome(ApprovalDecision.Expired, "system", "no decision in time", null);
        await rig.RunAsync(wait.Resume, new TestSegment { Answers = [new RequestAnswer(wait.Requests[0].RequestId, expired, null, "system", rig.Host.Time.GetUtcNow())] });

        rig.Refund.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Decision, call.State).Should().Be((ToolDecisionKind.Expired, ToolCallState.Rejected));
    }

    [Fact]
    public async Task A_run_its_host_ended_without_a_step_is_not_advanced()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();
        await rig.Runs.ProjectAsync(cursor.Tenant, cursor.Run, new RunProjection { Status = RunStatus.Cancelled, Sequence = 1, At = rig.Host.Time.GetUtcNow() }, Ct);
        var lost = await rig.StartAsync("Another question");
        await rig.Runs.ProjectAsync(lost.Tenant, lost.Run, new RunProjection { Status = RunStatus.Failed, Sequence = 1, At = rig.Host.Time.GetUtcNow() }, Ct);
        var timedOut = await rig.StartAsync("A third question");
        var error = AgentErrorCatalogue.Create(AgentErrorCodes.RunTimeLimit, "The run's active time ended.");
        await rig.Runs.ProjectAsync(timedOut.Tenant, timedOut.Run, new RunProjection
        {
            Status = RunStatus.Failed,
            Sequence = 1,
            At = rig.Host.Time.GetUtcNow(),
            End = new RunEnd { Reason = RunEndReason.TimeLimit, Status = RunStatus.Failed, Error = error },
        }, Ct);

        var cancelled = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var failed = await rig.Stepper().AdvanceAsync(lost, new TestSegment(), Ct);

        ((StepOutcome.Finished)cancelled).Completion.Should().Match<RunCompletion>(c => c.Status == RunStatus.Cancelled && c.Reason == RunEndReason.Cancelled);
        ((StepOutcome.Finished)failed).Completion.Should().Match<RunCompletion>(c => c.Status == RunStatus.Failed && c.Reason == RunEndReason.HostFailed);
        var ended = await rig.Stepper().AdvanceAsync(timedOut, new TestSegment(), Ct);
        ((StepOutcome.Finished)ended).Completion.Should().BeEquivalentTo(new RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.TimeLimit, Error = error });
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_failure_of_the_gateway_itself_ends_nothing_and_is_thrown_for_the_host_to_repeat_the_step()
    {
        await using var rig = await RigAsync([ScriptedResponse.Failing(new GatewayUnavailableException("the usage ledger is down", null)), ScriptedSteps.Answer("Done.")],
            host: h => h.WithModelGateway(g => g.WithSetting("Retry:MaxAttempts", "1")));
        var cursor = await rig.StartAsync();

        var advance = () => rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();

        (await advance.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.GatewayUnavailable);
        (await rig.RecordAsync(cursor)).Should().Match<RunRecord>(r => !r.IsTerminal && r.NextStep == 0);
        var repeated = await rig.RunAsync(cursor);
        repeated.Last().Should().BeOfType<StepOutcome.Finished>().Which.Completion.Output.Should().Be("Done.");
    }

    [Fact]
    public async Task A_parameter_that_the_model_does_not_support_is_dropped_with_a_warning()
    {
        var logs = new CapturingLogs();
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("plain", capabilities: ModelCapabilities.Streaming | ModelCapabilities.Tools))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/plain").WithParameters(p => p with { ReasoningEffort = "high" }))
            .WithServices(s => s.AddLogging(b => b.AddProvider(logs)))
            .Idle()
            .BuildAsync(Ct);
        host.Model("plain").Enqueue(ScriptedSteps.Answer("Done."));
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var stepper = (Prism.Agents.Runtime.RunStepper)host.Services.GetRequiredService<IRunStepper>();

        var outcome = await stepper.AdvanceAsync(RunCursor.Start(handle.Tenant, handle.Id), new TestSegment(), Ct);

        outcome.Should().BeOfType<StepOutcome.Finished>();
        host.Model("plain").Requests.Single().Options!.Reasoning.Should().BeNull();
        logs.Messages.Should().ContainSingle(m => m.Contains("reasoning effort 'high' is dropped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_replayed_step_resolves_no_route_and_drops_no_parameter_again()
    {
        var logs = new CapturingLogs();
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("plain", capabilities: ModelCapabilities.Streaming | ModelCapabilities.Tools))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/plain").WithParameters(p => p with { ReasoningEffort = "high" }))
            .WithServices(s => s.AddLogging(b => b.AddProvider(logs)))
            .Idle()
            .BuildAsync(Ct);
        host.Model("plain").Enqueue(ScriptedSteps.Answer("Done."));
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);
        var services = host.Services;
        var journal = new RecordingJournal(services.GetRequiredService<IStepJournal>()) { CrashBefore = "T5" };
        Prism.Agents.Runtime.RunStepper Stepper() => new(services, journal, services.GetRequiredService<ISessionStore>(), services.GetRequiredService<ITenantStore>(),
            services.GetRequiredService<IAgentCatalog>(), host.Time);
        var crash = () => Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();

        var replay = await Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().BeOfType<StepOutcome.Finished>();
        logs.Messages.Count(m => m.Contains("is dropped", StringComparison.Ordinal)).Should().Be(1, "the replay reached no model, so nothing was mapped for one");
    }

    [Fact]
    public async Task A_steps_active_time_is_committed_and_the_next_steps_deadline_is_what_remains()
    {
        // The tool takes longer than the default limit of a call, 60 seconds (WP-2.3), which this test does not exercise.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            a => a.WithLimits(l => l with { MaxActiveTime = TimeSpan.FromMinutes(10) }), h => h.WithOptions(o => o.Tools.DefaultTimeout = TimeSpan.FromMinutes(5)));
        rig.Find.Delays(TimeSpan.FromSeconds(90));
        var cursor = await rig.StartAsync();

        var first = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        while (!first.IsCompleted)
        {
            await Task.Delay(5, Ct);
            rig.Host.Time.Advance(TimeSpan.FromSeconds(30));
        }

        var next = (StepOutcome.Continue)await first;
        var used = (await rig.RecordAsync(cursor)).ActiveTime;
        used.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(90)).And.BeLessThan(TimeSpan.FromMinutes(3));
        var before = rig.Host.Time.GetUtcNow();
        await rig.Stepper().AdvanceAsync(next.Next, new TestSegment(), Ct);

        rig.Gateway.Requests.Last().Deadline.Should().Be(before + (TimeSpan.FromMinutes(10) - used));
        (await rig.RecordAsync(cursor)).ActiveTime.Should().Be(used, "the clock did not move during the second step");
    }

    private sealed class CapturingLogs : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLogs owner) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => owner.Messages.Enqueue(formatter(state, exception));
        }
    }
}
