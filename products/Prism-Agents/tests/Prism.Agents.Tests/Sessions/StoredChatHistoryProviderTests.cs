using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Orchestration;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Sessions;

/// <summary>WP-5.1: sessions and history (design 07, section 2; MEM-1, STO-1). A step's agent reads the session through the history provider over
/// the session store, its new messages are stored with the step's commit, and the session's rules hold at the start of a run.</summary>
[Trait("Category", "Component")]
public sealed class StoredChatHistoryProviderTests
{
    [Fact]
    public async Task A_second_run_of_a_session_sees_the_first_runs_messages()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped on Monday."), ScriptedSteps.Answer("Order 43 ships tomorrow.")]);
        var first = await rig.StartAsync("Where is my order 42?");
        await rig.RunAsync(first);
        var session = (await rig.RecordAsync(first)).Session;

        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask("And order 43?")] }, Ct);
        await rig.RunAsync(RunCursor.Start(handle.Tenant, handle.Id));

        rig.Model.Requests[1].Messages.Select(m => (m.Role, m.Text)).Should().Equal(
            (ChatRole.User, "Where is my order 42?"), (ChatRole.Assistant, "Order 42 shipped on Monday."), (ChatRole.User, "And order 43?"));
        (await rig.HistoryAsync(first)).Select(m => m.Text).Should().Equal("Where is my order 42?", "Order 42 shipped on Monday.", "And order 43?", "Order 43 ships tomorrow.");
    }

    [Fact]
    public async Task A_replayed_step_appends_nothing_twice()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")]);
        var cursor = await rig.StartAsync();
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T5" };

        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        await rig.RunAsync(cursor);

        var history = await rig.HistoryAsync(cursor);
        history.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        history.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Should().ContainSingle();
    }

    [Fact]
    public async Task A_step_that_does_not_commit_leaves_no_message_behind()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped.")]);
        var cursor = await rig.StartAsync();
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T5" };

        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();

        (await rig.HistoryAsync(cursor)).Should().ContainSingle("only the input is in the session until the step commits");
    }

    [Fact]
    public async Task Every_content_type_of_a_step_round_trips_through_the_session()
    {
        await using var rig = await RigAsync([new ScriptedResponse { Text = "It shipped.", Reasoning = "The order table says so." }.WithUsage(20, 5)]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var stored = await rig.Host.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(cursor.Tenant, (await rig.RecordAsync(cursor)).Session, MessageRange.All, Ct).ToListAsync(Ct);
        stored.Should().OnlyContain(m => SessionMessageCodec.FormatVersionOf(m.Content) == SessionMessageCodec.CurrentFormatVersion);
        var answer = stored[^1].ToChatMessage();
        answer.Contents.OfType<TextReasoningContent>().Should().ContainSingle().Which.Text.Should().Be("The order table says so.");
        answer.Text.Should().Be("It shipped.");
    }

    [Fact]
    public void A_message_of_a_later_format_is_refused_rather_than_read_wrongly()
    {
        var content = SessionMessageCodec.Encode(new ChatMessage(ChatRole.User, "hello"));
        var later = System.Text.Json.Nodes.JsonNode.Parse(content.GetRawText())!;
        later[SessionMessageCodec.FormatVersionProperty] = SessionMessageCodec.CurrentFormatVersion + 1;

        var read = () => SessionMessageCodec.Decode(System.Text.Json.JsonElement.Parse(later.ToJsonString()));

        read.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.SessionFormatUnsupported);
        SessionMessageCodec.Decode(content).Text.Should().Be("hello");
        SessionMessageCodec.FormatVersionOf(System.Text.Json.JsonElement.Parse("""{"role":"user"}""")).Should().Be(1, "the first release wrote no version");
    }

    [Fact]
    public async Task A_start_on_a_session_that_another_run_holds_is_refused_with_session_busy()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var first = await rig.Host.Runner.StartAsync(Hosts.Request(), Ct);

        var second = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = first.Session, Input = [Ask("Again?")] }, Ct).AsTask();

        var refused = (await second.Should().ThrowAsync<RunRefusedException>()).Which;
        (refused.Error.Code, refused.Error.Kind, refused.Error.Retryable).Should().Be((AgentErrorCodes.SessionBusy, ErrorKind.Conflict, true));
        (await rig.Runs.ListAsync(first.Tenant, new RunQuery { Session = first.Session }, Ct)).Items.Should().ContainSingle("nothing of the refused start exists");
        (await rig.HistoryAsync(RunCursor.Start(first.Tenant, first.Id))).Should().ContainSingle("its input was not appended");
    }

    [Fact]
    public async Task A_retried_start_of_the_run_that_holds_the_session_is_not_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var run = RunId.New(rig.Host.Time);
        var request = new RunRequest { Agent = "support", Run = run, Session = SessionId.New(rig.Host.Time), Input = [Ask()] };
        var first = await rig.Host.Runner.StartAsync(request, Ct);

        var again = await rig.Host.Runner.StartAsync(request, Ct);

        again.Id.Should().Be(first.Id);
    }

    [Fact]
    public async Task A_start_that_queues_waits_for_the_run_that_holds_the_session_to_end()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Order 43 ships tomorrow.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), runHost: true);
        var first = await rig.Host.Runner.StartAsync(Hosts.Request("Refund order 42."), Ct);
        await rig.StatusAsync(first, RunStatus.WaitingForApproval);

        var queued = rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Session = first.Session,
            Input = [Ask("And order 43?")],
            WhenSessionBusy = SessionBusyBehavior.Queue,
        }, Ct).AsTask();
        queued.IsCompleted.Should().BeFalse("the session is held by the run that waits for its approval");
        await first.CancelAsync("not needed", Ct);
        var second = await queued.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        var result = await second.WaitAsync(Ct);

        result.Status.Should().Be(RunStatus.Completed);
        (await first.WaitAsync(Ct)).Status.Should().Be(RunStatus.Cancelled);
        rig.Model.Requests[^1].Messages.Select(m => m.Text).Should().StartWith("Refund order 42.");
    }

    [Fact]
    public async Task Another_users_session_cannot_be_continued_without_sessions_continue_any()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped."), ScriptedSteps.Answer("Continued.")]);
        var mine = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", User = new RunPrincipal(new UserId("ana")), Input = [Ask()] }, Ct);
        await rig.RunAsync(RunCursor.Start(mine.Tenant, mine.Id));
        var bob = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "bob")], "test"));

        var theirs = () => rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Session = mine.Session,
            User = new RunPrincipal(new UserId("bob")),
            Caller = bob,
            Input = [Ask("Show me Ana's order.")],
        }, Ct).AsTask();

        (await theirs.Should().ThrowAsync<PermissionDeniedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        (await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(mine.Tenant, AuditRange.All, Ct).ToListAsync(Ct))
            .Should().Contain(r => r.Action == "authorization.refused" && r.TargetKind == "session" && r.TargetId == mine.Session.Value);
        var own = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = mine.Session, User = new RunPrincipal(new UserId("ana")), Input = [Ask("And now?")] }, Ct);
        own.Session.Should().Be(mine.Session, "the session's own user continues it");
    }

    [Fact]
    public async Task A_user_with_sessions_continue_any_continues_another_users_session()
    {
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.IsGrantedAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<TenantId>(), Permissions.SessionsContinueAny, Arg.Any<ResourceRef?>(), Arg.Any<CancellationToken>())
            .Returns(true);
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped.")], host: h => h.WithServices(s => s.AddSingleton(authorizer)));
        var mine = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", User = new RunPrincipal(new UserId("ana")), Input = [Ask()] }, Ct);
        await rig.RunAsync(RunCursor.Start(mine.Tenant, mine.Id));

        var lead = await rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Session = mine.Session,
            User = new RunPrincipal(new UserId("lead")),
            Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "lead")], "test")),
            Input = [Ask("Taking over.")],
        }, Ct);

        lead.Session.Should().Be(mine.Session);
        await authorizer.Received(1).IsGrantedAsync(Arg.Any<ClaimsPrincipal>(), mine.Tenant, Permissions.SessionsContinueAny, ResourceRef.Session(mine.Session), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_expired_session_cannot_be_continued()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped.")], host: h => h.WithOptions(o => o.Sessions.Retention = TimeSpan.FromDays(30)));
        var first = await rig.StartAsync();
        await rig.RunAsync(first);
        var session = await rig.Host.Services.GetRequiredService<ISessionStore>().GetAsync(first.Tenant, (await rig.RecordAsync(first)).Session, Ct);
        session!.ExpiresAt.Should().Be(session.CreatedAt + TimeSpan.FromDays(30), "a new session expires after the deployment's retention");

        rig.Host.Time.Advance(TimeSpan.FromDays(30));
        var late = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session.Id, Input = [Ask("Still there?")] }, Ct).AsTask();

        (await late.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SessionExpired);
    }
    [Fact]
    public async Task Of_two_starts_on_one_session_that_both_pass_the_check_one_alone_is_created_and_the_other_is_refused()
    {
        var reads = new SessionReadBarrier(2);
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped.")], host: h => h.WithServices(reads.Wrap));
        var first = await rig.StartAsync();
        await rig.RunAsync(first);
        var session = (await rig.RecordAsync(first)).Session;
        reads.Arm();

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(async () =>
        {
            try
            {
                return (Run: (RunId?)(await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask($"Question {i}?")] }, Ct)).Id, Code: (string?)null);
            }
            catch (RunRefusedException refused)
            {
                return (Run: null, Code: refused.Error.Code);
            }
        }, Ct)));

        reads.Arrived.Should().Be(2, "both starts read the session's runs before either created its run");
        var created = outcomes.Should().ContainSingle(o => o.Run != null).Subject.Run!.Value;
        outcomes.Should().ContainSingle(o => o.Code == AgentErrorCodes.SessionBusy, "the store refuses the second in the transaction that would create it");
        (await rig.Runs.ListAsync(first.Tenant, new RunQuery { Session = session }, Ct)).Items.Select(r => r.Id).Should().BeEquivalentTo([first.Run, created]);
        (await rig.HistoryAsync(first)).Should().HaveCount(3, "the refused start's input was not appended");
    }

    [Fact]
    public async Task Of_two_queued_starts_on_one_session_that_both_pass_the_check_the_second_waits_for_the_first_to_end()
    {
        var reads = new SessionReadBarrier(2);
        await using var rig = await RigAsync(
            [ScriptedSteps.Answer("Order 42 shipped."), ScriptedSteps.Answer("First answer."), ScriptedSteps.Answer("Second answer.")],
            host: h => h.WithServices(reads.Wrap), runHost: true);
        var first = await rig.Host.Runner.StartAsync(Hosts.Request("Where is my order 42?"), Ct);
        await first.WaitAsync(Ct);
        reads.Arm();

        var handles = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(async () => await rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Session = first.Session,
            Input = [Ask($"Question {i}?")],
            WhenSessionBusy = SessionBusyBehavior.Queue,
        }, Ct), Ct))).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var results = await Task.WhenAll(handles.Select(h => h.WaitAsync(Ct).AsTask()));

        reads.Arrived.Should().BeGreaterThanOrEqualTo(2);
        results.Should().OnlyContain(r => r.Status == RunStatus.Completed);
        var records = (await rig.Runs.ListAsync(first.Tenant, new RunQuery { Session = first.Session }, Ct)).Items.OrderBy(r => r.CreatedAt).ToList();
        records.Should().HaveCount(3);
        rig.Model.Requests[^1].Messages.Select(m => m.Text).Should().HaveCount(5, "the later run read the earlier run's whole turn: it began after the earlier one ended");
    }

    [Fact]
    public async Task A_queued_start_waits_for_a_holder_that_is_created_and_not_yet_started_on_the_host()
    {
        // The window the test above hit under load: the start that holds the session has created its run and has not yet started it on the
        // host, which then knows nothing of it, so the run's handle had no result to give (run.not_ended) and the queued start failed.
        var gate = new HostStartGate();
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped."), ScriptedSteps.Answer("First answer."), ScriptedSteps.Answer("Second answer.")],
            host: h => h.WithServices(s => s.Decorate<IRunHost>((inner, _) => new GatedRunHost(inner, gate))), runHost: true);
        var first = await rig.Host.Runner.StartAsync(Hosts.Request("Where is my order 42?"), Ct);
        await first.WaitAsync(Ct);
        gate.Arm();

        var holder = Task.Run(async () => await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = first.Session, Input = [Ask("Question 0?")] }, Ct), Ct);
        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        var queued = Task.Run(async () => await rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = "support",
            Session = first.Session,
            Input = [Ask("Question 1?")],
            WhenSessionBusy = SessionBusyBehavior.Queue,
        }, Ct), Ct);
        await RunEndReasonTests.WaitUntilAsync(() => gate.LookedUp(gate.HeldRun) || queued.IsCompleted);
        gate.Release();

        var handles = await Task.WhenAll(holder, queued).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var results = await Task.WhenAll(handles.Select(h => h.WaitAsync(Ct).AsTask())).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        results.Should().OnlyContain(r => r.Status == RunStatus.Completed);
        rig.Model.Requests[^1].Messages.Select(m => m.Text).Should().Equal(["Where is my order 42?", "Order 42 shipped.", "Question 0?", "First answer.", "Question 1?"],
            "the queued run began after the holder ended");
    }

    // Holds the host's start of the first run started once armed, until released; counts the host's lookups of each run's state.
    private sealed class HostStartGate
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<RunId, int> _lookups = new();
        private int _armed;

        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RunId HeldRun { get; private set; }

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Release() => _release.TrySetResult();

        public bool LookedUp(RunId run) => _lookups.TryGetValue(run, out var count) && count > 0;

        public void Lookup(RunId run) => _lookups.AddOrUpdate(run, 1, (_, n) => n + 1);

        public async ValueTask BeforeStartAsync(RunId run, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                HeldRun = run;
                Held.TrySetResult();
                await _release.Task.WaitAsync(ct);
            }
        }
    }

    private sealed class GatedRunHost(IRunHost inner, HostStartGate gate) : IRunHost
    {
        public RunHostDescriptor Descriptor => inner.Descriptor;

        public async ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct)
        {
            await gate.BeforeStartAsync(request.Run, ct);
            return await inner.StartAsync(request, ct);
        }

        public ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct) => inner.AnswerAsync(tenant, run, answer, ct);

        public ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.CancelAsync(tenant, run, reason, ct);

        public ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.SuspendAsync(tenant, run, reason, ct);

        public ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct) => inner.ResumeAsync(tenant, run, reason, ct);

        public ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct)
        {
            gate.Lookup(run);
            return inner.GetStateAsync(tenant, run, ct);
        }

        public IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, CancellationToken ct) =>
            inner.ReadEventsAsync(tenant, run, afterSequence, follow, ct);

        public ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.EraseAsync(tenant, run, ct);

        public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct) => inner.EraseTenantAsync(tenant, ct);
    }

    // A run store whose reads of a session's runs, once armed, wait until a number of them have arrived: two starts then both pass the session's
    // check before either creates its run.
    private sealed class SessionReadBarrier(int parties)
    {
        private readonly int _parties = parties;
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;
        private volatile bool _armed;

        public int Arrived => Volatile.Read(ref _arrived);

        public void Arm() => _armed = true;

        public void Wrap(IServiceCollection services)
        {
            var original = services.Last(d => d.ServiceType == typeof(IRunStore));
            services.Remove(original);
            services.AddSingleton<IRunStore>(sp => new Store(this, (IRunStore)original.ImplementationFactory!(sp)));
        }

        private async ValueTask ArriveAsync(CancellationToken ct)
        {
            if (!_armed)
            {
                return;
            }

            if (Interlocked.Increment(ref _arrived) >= _parties)
            {
                _all.TrySetResult();
            }

            await _all.Task.WaitAsync(ct);
        }

        private sealed class Store(SessionReadBarrier owner, IRunStore inner) : IRunStore
        {
            public StoreDescriptor Descriptor => inner.Descriptor;

            public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct) => inner.CreateAsync(tenant, run, ct);

            public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.GetAsync(tenant, run, ct);

            public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(tenant, idempotencyKey, ct);

            public async ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct)
            {
                var page = await inner.ListAsync(tenant, query, ct);
                if (query.Session is not null)
                {
                    await owner.ArriveAsync(ct);
                }

                return page;
            }

            public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct) => inner.SetHostReferenceAsync(tenant, run, hostReference, ct);

            public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) => inner.ProjectAsync(tenant, run, projection, ct);

            public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.DeleteAsync(tenant, run, ct);
        }
    }
}
