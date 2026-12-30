using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Tests;

/// <summary>The chat app's back end on a migrated database (T9.1): the stores, the runner with attachments, the chat service, the follower that
/// writes each turn, the work after a turn, and the fake planes.</summary>
public sealed class ChatRig : IAsyncDisposable
{
    private ChatRig(NpgsqlDataSource data, string owner)
    {
        Data = data;
        Owner = owner;
        Source = new StudioDataSource(data);
        Apps = new PostgreSqlAppStore(Source);
        Sessions = new PostgreSqlSessionStore(Source, TimeProvider.System);
        Links = new PostgreSqlRunLinkStore(Source, TimeProvider.System);
        Conversations = new PostgreSqlConversationStore(Source);
        Attachments = new PostgreSqlAttachmentStore(Source);
        Jobs = new PostgreSqlJobQueue(Source, TimeProvider.System);
        Runner = new AppRunner(Apps, Sessions, Links, new PostgreSqlRunIdempotency(Source, TimeProvider.System), new PostgreSqlWorkspaceStates(Source), Agents, TimeProvider.System,
            permissions: Permissions, runs: Runs, attachments: Attachments);
        Components = new RunComponents(Agents, Links, new AgentsEventProjector(), Runs);
        Chat = new ChatService(Apps, Sessions, Conversations, Attachments, Runner, Components, Agents, TimeProvider.System, Permissions);
        Writer = new RunTurnWriter(Sessions, Links, TimeProvider.System, new AfterTurnQueue(Jobs));
        Follower = new RunFollower(Apps, Components, Writer);
        Worker = new AfterTurnWorker(Apps, Sessions, Conversations, NullLogger<AfterTurnWorker>.Instance, Models);
        AfterTurn = new AfterTurnService(Jobs, Worker, TimeProvider.System, NullLogger<AfterTurnService>.Instance);
        Retention = new SessionRetention(Source, new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System),
            Conversations, Attachments, Chat, TimeProvider.System, NullLogger<SessionRetention>.Instance);
    }

    public static readonly Guid Ana = Guid.Parse("0195f0a0-0000-7000-8000-000000000001");

    public static readonly Guid Bo = Guid.Parse("0195f0a0-0000-7000-8000-000000000002");

    public NpgsqlDataSource Data { get; }

    public string Owner { get; }

    public StudioDataSource Source { get; }

    public PostgreSqlAppStore Apps { get; }

    public PostgreSqlSessionStore Sessions { get; }

    public PostgreSqlRunLinkStore Links { get; }

    public PostgreSqlConversationStore Conversations { get; }

    public PostgreSqlAttachmentStore Attachments { get; }

    public PostgreSqlJobQueue Jobs { get; }

    public IPermissionService Permissions { get; } = Substitute.For<IPermissionService>();

    public FakeAgentPlane Agents { get; } = new FakeAgentPlane()
        .AddAgent(new FakeAgent("support--plain", "v1") { Output = "It shipped on Monday." })
        .AddAgent(new FakeAgent("support--triage", "v1") { Question = "Which order?", Output = "Found it." })
        .AddAgent(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:finance"], Output = "Refunded." });

    public FakeRunPlane Runs { get; } = new FakeRunPlane()
        .AddWorkflow(new FakeWorkflow("support--flow", "1.0.0") { Result = JsonSerializer.SerializeToElement(new { node = "say", text = "Order A-7 shipped." }) })
        .AddWorkflow(new FakeWorkflow("support--team", "1.0.0") { Result = JsonSerializer.SerializeToElement(new { node = "manager", text = "The team agreed: A-7 shipped." }) });

    public FakeModelPlane Models { get; } = new();

    public AppRunner Runner { get; }

    public RunComponents Components { get; }

    public ChatService Chat { get; }

    public RunTurnWriter Writer { get; }

    public RunFollower Follower { get; }

    public AfterTurnWorker Worker { get; }

    public AfterTurnService AfterTurn { get; }

    public SessionRetention Retention { get; }

    public static async Task<ChatRig> CreateAsync(PostgreSqlFixture postgres)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var rig = new ChatRig(NpgsqlDataSource.Create(app), owner);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
        await command.ExecuteNonQueryAsync();
        return rig;
    }

    public static Caller Member(Guid? user = null, WorkspaceRole role = WorkspaceRole.Viewer) =>
        new(CallerKind.Member, new Principal(Make.Acme, "user:" + (user ?? Ana), PrincipalKind.User).WithPermissions(PermissionMap.For(role)));

    /// <summary>A live chat app over an artefact.</summary>
    public async Task<App> ChatAppAsync(string slug, string artefact = "support--plain", DesignKind design = DesignKind.Agent, AppAccess access = AppAccess.Members,
        object? settings = null)
    {
        var app = Domain.App.Create(Guid.CreateVersion7(), Make.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), design, slug, slug, AppKind.Chat, Guid.CreateVersion7(),
            DateTimeOffset.UtcNow).Value;
        app.SetAccess(access, DateTimeOffset.UtcNow);
        if (settings is not null)
        {
            app.Configure(JsonSerializer.SerializeToElement(settings), DateTimeOffset.UtcNow);
        }

        app.PublishEntry(design == DesignKind.Agent ? new AppEntry(ArtefactKind.Agent, artefact, "v1") : new AppEntry(ArtefactKind.Workflow, artefact, "1.0.0"), DateTimeOffset.UtcNow);
        await Apps.AddAsync(app, CancellationToken.None);
        return app;
    }

    /// <summary>A turn, its run followed to its end or its wait.</summary>
    public async Task<ChatTurnStarted> TurnAsync(App app, string text, Guid? session = null, Caller? caller = null, IReadOnlyList<Guid>? attachments = null, object? fields = null)
    {
        var started = await Chat.TurnAsync(caller ?? Member(), app.Slug, session, new ChatTurnRequest(text)
        {
            Attachments = attachments ?? [],
            Fields = fields is null ? Plans.PlanJson.EmptyObject : JsonSerializer.SerializeToElement(fields),
        }, CancellationToken.None);
        started.IsSuccess.Should().BeTrue(started.Error?.ToString());
        await Follower.FollowAsync(new FollowedRun(Make.Acme, started.Value!.Run, app.Id, started.Value.Session), CancellationToken.None);
        return started.Value;
    }

    public async Task<Guid> UploadAsync(App app, string name, string type, byte[] bytes, Caller? caller = null)
    {
        var uploaded = await Chat.UploadAsync(caller ?? Member(), app.Slug, name, type, new MemoryStream(bytes), CancellationToken.None);
        uploaded.IsSuccess.Should().BeTrue(uploaded.Error?.ToString());
        return uploaded.Value!.Id;
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public ValueTask DisposeAsync() => Data.DisposeAsync();
}

/// <summary>A rate limiter that admits every request but those of the limit it is told to refuse, and keeps what was taken.</summary>
public sealed class ScriptedLimiter : Infrastructure.Limits.IRateLimiter
{
    /// <summary>The name of the limit to refuse; none when null.</summary>
    public string? Refuse { get; set; }

    public List<(string Limit, string Key)> Taken { get; } = [];

    public ValueTask<Infrastructure.Limits.RateDecision> TryAcquireAsync(Infrastructure.Limits.RateLimit limit, string key, CancellationToken ct)
    {
        Taken.Add((limit.Name, key));
        var now = DateTimeOffset.UtcNow;
        return ValueTask.FromResult(limit.Name == Refuse
            ? Infrastructure.Limits.RateDecision.Refuse(now.AddSeconds(30), now)
            : Infrastructure.Limits.RateDecision.Admit(now.AddSeconds(30)));
    }
}

/// <summary>A chat client that answers with a text and counts its calls.</summary>
public sealed class ScriptedChat(Func<string> answer) : IChatClient
{
    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer())));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>T9.1: a turn is a governed run of the app, against an agent, a team and a flow; a message to a session whose run asks one question
/// answers it; a session whose run runs is busy, and one whose run waits on an approval is waiting.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChatTurnTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(DesignKind.Agent, "support--plain", "It shipped on Monday.")]
    [InlineData(DesignKind.Team, "support--team", "The team agreed: A-7 shipped.")]
    [InlineData(DesignKind.Flow, "support--flow", "Order A-7 shipped.")]
    public async Task A_turn_is_a_run_of_the_app_whose_answer_the_follower_writes(DesignKind design, string artefact, string answer)
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help", artefact, design);

        var turn = await rig.TurnAsync(app, "Where is A-7?");

        var link = (await rig.Links.GetAsync(Make.Acme, turn.Run, Ct))!;
        (link.App, link.Session, link.Trigger, link.FinalStatus).Should().Be((app.Id, turn.Session, RunTrigger.Chat, "completed"));
        var transcript = await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct);
        transcript.Select(m => (m.Role, m.Text, m.Run)).Should().Equal(("user", "Where is A-7?", turn.Run), ("assistant", answer, turn.Run));
        (await rig.Sessions.GetAsync(Make.Acme, turn.Session, Ct))!.BusyRun.Should().BeNull("the run ended and released its session");

        var next = await rig.TurnAsync(app, "And B-2?", turn.Session);
        next.Session.Should().Be(turn.Session);
        next.Run.Should().NotBe(turn.Run, "every turn is a run of its own");
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct)).Should().HaveCount(4);
    }

    [Fact]
    public async Task A_question_the_run_raises_is_answered_by_the_next_message_in_the_same_session()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("triage", "support--triage");
        var asked = await rig.TurnAsync(app, "Where is my order?");
        (await rig.Agents.GetRunAsync(AppRunner.AppPrincipal(app), asked.Run, Ct))!.Status.Should().Be("WaitingForInput");

        var answered = await rig.TurnAsync(app, "A-1009", asked.Session);

        answered.Run.Should().Be(asked.Run, "the answer goes to the waiting run, not to a new one");
        answered.Answered.Should().NotBeNull();
        (await rig.Agents.GetRunAsync(AppRunner.AppPrincipal(app), asked.Run, Ct))!.Status.Should().Be("Completed");
        var transcript = await rig.Sessions.ReadMessagesAsync(Make.Acme, asked.Session, Ct);
        transcript.Select(m => (m.Role, m.Text)).Should().Equal(("user", "Where is my order?"), ("notice", "Which order?"), ("user", "A-1009"), ("assistant", "Found it."));
        transcript.Should().OnlyContain(m => m.Run == asked.Run);
        (await rig.Sessions.GetAsync(Make.Acme, asked.Session, Ct))!.BusyRun.Should().BeNull();
    }

    [Fact]
    public async Task A_message_that_answers_a_waiting_question_is_admitted_under_the_limits_of_a_turn()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("triage", "support--triage");
        var asked = await rig.TurnAsync(app, "Where is my order?");
        var limiter = new ScriptedLimiter();
        var chat = new ChatService(rig.Apps, rig.Sessions, rig.Conversations, rig.Attachments, rig.Runner, rig.Components, rig.Agents, TimeProvider.System, rig.Permissions, limiter);

        limiter.Refuse = Infrastructure.Limits.RateLimit.AppCaller.Name;
        var refused = await chat.TurnAsync(ChatRig.Member(), "triage", asked.Session, new ChatTurnRequest("A-1009"), Ct);

        refused.Error!.Code.Should().Be(StudioErrors.RateLimited, "the answer starts no run, and is still one caller's request of the app");
        refused.Error.Details.Should().ContainKey("retryAfter");
        (await rig.Agents.GetRunAsync(AppRunner.AppPrincipal(app), asked.Run, Ct))!.Status.Should().Be("WaitingForInput", "a refused answer is not given to the run");

        limiter.Refuse = null;
        var answered = await chat.TurnAsync(ChatRig.Member(), "triage", asked.Session, new ChatTurnRequest("A-1009"), Ct);

        answered.Value!.Answered.Should().NotBeNull();
        limiter.Taken.Should().Contain((Infrastructure.Limits.RateLimit.App.Name, app.Id.ToString("N")))
            .And.Contain((Infrastructure.Limits.RateLimit.AppCaller.Name, AppRunner.CallerLimitKey(app.Id, ChatRig.Member())), "the limits and their keys are a turn's");
    }

    [Fact]
    public async Task A_session_whose_run_waits_on_an_approval_is_waiting_and_one_whose_run_runs_is_busy()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var refunds = await rig.ChatAppAsync("refunds", "support--refunds");
        var waiting = await rig.TurnAsync(refunds, "Refund A-7.");
        var again = await rig.Chat.TurnAsync(ChatRig.Member(), "refunds", waiting.Session, new ChatTurnRequest("Hello?"), Ct);
        again.Error!.Code.Should().Be(StudioErrors.SessionWaiting);

        var plain = await rig.ChatAppAsync("plain");
        var done = await rig.TurnAsync(plain, "First.");
        (await rig.Sessions.TryTakeAsync(Make.Acme, done.Session, new RunId("run_elsewhere"), Ct)).Should().BeTrue();
        var busy = await rig.Chat.TurnAsync(ChatRig.Member(), "plain", done.Session, new ChatTurnRequest("Second."), Ct);
        busy.Error!.Code.Should().Be(StudioErrors.SessionBusy);
    }

    [Fact]
    public async Task A_turn_is_refused_without_text_without_the_first_turns_fields_and_on_an_app_that_is_no_chat()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("intake", settings: new { fields = new[] { new { name = "orderId", label = "Order", type = "text", required = true } } });
        (await rig.Chat.TurnAsync(ChatRig.Member(), "intake", null, new ChatTurnRequest(" "), Ct)).Error!.Code.Should().Be("studio.validation");
        var missing = await rig.Chat.TurnAsync(ChatRig.Member(), "intake", null, new ChatTurnRequest("Hi"), Ct);
        missing.Error!.Fields.Should().ContainSingle().Which.Field.Should().Be("fields.orderId");
        var given = await rig.TurnAsync(app, "Hi", fields: new { orderId = "A-7" });
        (await rig.TurnAsync(app, "Thanks", given.Session)).Session.Should().Be(given.Session, "the fields are asked before the first turn only");

        var api = Domain.App.Create(Guid.CreateVersion7(), Make.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, "api", "api", AppKind.Api, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        api.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(api, Ct);
        (await rig.Chat.TurnAsync(ChatRig.Member(), "api", null, new ChatTurnRequest("Hi"), Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task The_stream_names_the_session_hides_what_the_app_does_not_show_and_after_an_answer_starts_after_the_question()
    {
        var turn = new ChatTurnStarted(new RunId("run_1"), Guid.NewGuid(), Make.App(kind: AppKind.Chat), new Principal(Make.Acme, "user:ana", PrincipalKind.User));
        StudioEvent E(string id, string type, object data) => new(id, type, JsonSerializer.SerializeToElement(data));
        var events = new[]
        {
            E("1.0", "run.started", new { runId = "run_1" }), E(string.Empty, "reasoning.delta", new { text = "hm" }), E("2.0", "tool.started", new { toolCallId = "c" }),
            E("3.0", "input.requested", new { requestId = "q1" }), E("4.0", "input.received", new { requestId = "q1" }), E("5.0", "run.completed", new { runId = "run_1" }),
        };

        var shown = await ChatRoutes.Shape(events.ToAsyncEnumerable(), turn, new ChatSettings { ShowReasoning = false, ShowToolCalls = false }, Ct).ToListAsync(Ct);
        shown.Select(e => e.Type).Should().Equal("run.started", "input.requested", "input.received", "run.completed");
        shown[0].Data.GetProperty("sessionId").GetString().Should().Be(turn.Session.ToString());

        var answered = await ChatRoutes.Shape(events.ToAsyncEnumerable(), turn with { Answered = "q1" }, new ChatSettings { ShowReasoning = true }, Ct).ToListAsync(Ct);
        answered.Select(e => e.Type).Should().Equal("input.received", "input.received", "run.completed");
        answered[0].Id.Should().BeEmpty("the answer's own event is transient");
    }
}

/// <summary>T9.1: attachments are uploaded within the app's type and size limits, are their uploader's, reach the run of the turn that names
/// them, and belong to that session alone.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AttachmentTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_of_a_type_or_size_the_app_does_not_take_is_refused()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        await rig.ChatAppAsync("help", settings: new { attachments = new { maxBytes = 16, maxFiles = 1, mediaTypes = new[] { "text/*" } } });
        await rig.ChatAppAsync("closed", settings: new { attachments = new { enabled = false } });

        (await rig.Chat.UploadAsync(ChatRig.Member(), "help", "note.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("short note")), Ct)).IsSuccess.Should().BeTrue();
        (await rig.Chat.UploadAsync(ChatRig.Member(), "help", "big.txt", "text/plain", new MemoryStream(new byte[17]), Ct)).Error!.Code.Should().Be(ChatErrors.AttachmentTooLarge);
        (await rig.Chat.UploadAsync(ChatRig.Member(), "help", "x.png", "image/png", new MemoryStream([1, 2]), Ct)).Error!.Code.Should().Be(ChatErrors.AttachmentRefused);
        (await rig.Chat.UploadAsync(ChatRig.Member(), "help", "empty.txt", "text/plain", new MemoryStream(), Ct)).Error!.Code.Should().Be("studio.validation");
        (await rig.Chat.UploadAsync(ChatRig.Member(), "help", "../../etc/x.txt", "text/plain", new MemoryStream([65]), Ct)).Value!.Name.Should().Be("x.txt", "a path is never kept");
        (await rig.Chat.UploadAsync(ChatRig.Member(), "closed", "note.txt", "text/plain", new MemoryStream([65]), Ct)).Error!.Code.Should().Be(ChatErrors.AttachmentRefused);

        var a = await rig.UploadAsync(await rig.Apps.FindBySlugAsync(Make.Acme, "help", Ct) ?? throw new InvalidOperationException(), "a.txt", "text/plain", [65]);
        var b = await rig.UploadAsync((await rig.Apps.FindBySlugAsync(Make.Acme, "help", Ct))!, "b.txt", "text/plain", [66]);
        (await rig.Chat.TurnAsync(ChatRig.Member(), "help", null, new ChatTurnRequest("Two") { Attachments = [a, b] }, Ct)).Error!.Fields.Should().ContainSingle()
            .Which.Field.Should().Be("attachments", "the app takes one file a turn");
    }

    [Fact]
    public async Task A_file_reaches_the_run_of_its_turn_and_no_other_session_or_person()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var bytes = Encoding.UTF8.GetBytes("Receipt for order A-7");
        var file = await rig.UploadAsync(app, "receipt.txt", "text/plain", bytes);

        var turn = await rig.TurnAsync(app, "What does this say?", attachments: [file]);

        var start = rig.Agents.StartOf(Make.Acme, turn.Run)!;
        var data = start.Input.Single().Contents.OfType<DataContent>().Single();
        data.MediaType.Should().Be("text/plain");
        data.Name.Should().Be("receipt.txt");
        data.Data.ToArray().Should().Equal(bytes);
        var question = (await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct))[0];
        question.Attachments.Should().ContainSingle().Which.Should().Be(new MessageAttachment(file.ToString(), "receipt.txt", "text/plain", bytes.Length));

        (await rig.Chat.TurnAsync(ChatRig.Member(), "help", null, new ChatTurnRequest("Again") { Attachments = [file] }, Ct)).Error!.Code
            .Should().Be(StudioErrors.NotFound, "the file is its first session's alone");
        (await rig.TurnAsync(app, "Once more", turn.Session, attachments: [file])).Session.Should().Be(turn.Session, "it is still its own session's");
        var bos = await rig.UploadAsync(app, "bo.txt", "text/plain", [1], ChatRig.Member(ChatRig.Bo));
        (await rig.Chat.TurnAsync(ChatRig.Member(), "help", null, new ChatTurnRequest("Not mine") { Attachments = [bos] }, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        var other = await rig.ChatAppAsync("other");
        (await rig.Chat.TurnAsync(ChatRig.Member(), "other", null, new ChatTurnRequest("Other app") { Attachments = [await rig.UploadAsync(app, "c.txt", "text/plain", [2])] }, Ct))
            .Error!.Code.Should().Be(StudioErrors.NotFound, "a file is for the app it was uploaded to");
        other.Should().NotBeNull();
    }

    [Fact]
    public async Task A_flows_run_is_given_the_files_by_name_type_size_and_blob()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("flow", "support--flow", DesignKind.Flow);
        var file = await rig.UploadAsync(app, "order.json", "application/json", Encoding.UTF8.GetBytes("{\"id\":\"A-7\"}"));

        var turn = await rig.TurnAsync(app, "Check this order.", attachments: [file]);

        var link = (await rig.Links.GetAsync(Make.Acme, turn.Run, Ct))!;
        var context = (await rig.Runs.ReadEventsAsync(ChatRig.Member().Principal, link.ComponentRef, 0, false, Ct).ToListAsync(Ct))
            .First(e => e.Type == "workflow.started").Payload.GetProperty("context");
        var given = context.GetProperty("files").EnumerateArray().Single();
        (given.GetProperty("id").GetGuid(), given.GetProperty("name").GetString(), given.GetProperty("mediaType").GetString(), given.GetProperty("blob").GetString())
            .Should().Be((file, "order.json", "application/json", PostgreSqlAttachmentStore.HashOf(Encoding.UTF8.GetBytes("{\"id\":\"A-7\"}"))));
    }
}

/// <summary>T9.1: who may use a chat app and whose its sessions are, row by row of L07, section 8.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class AccessTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static App AppOf(AppAccess access)
    {
        var app = Make.App(kind: AppKind.Chat);
        app.SetAccess(access, DateTimeOffset.UtcNow);
        return app;
    }

    public static TheoryData<string, AppAccess, bool, string?> Table => new()
    {
        // caller, the app's access, whether a grant or a scope names the app, the principal's subject (null: refused)
        { "member", AppAccess.Members, false, "user:ana" },
        { "member", AppAccess.Named, false, null },
        { "member", AppAccess.Named, true, "user:ana" },
        { "member", AppAccess.Link, false, null },
        { "member", AppAccess.Key, false, null },
        { "embed", AppAccess.Link, true, "app" },
        { "embed", AppAccess.Link, false, null },
        { "embed", AppAccess.Members, true, null },
        { "key", AppAccess.Key, false, "app" },
        { "key", AppAccess.Members, true, "app" },
        { "key", AppAccess.Members, false, null },
        { "builder", AppAccess.Named, false, "user:ana" },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task Each_row_of_the_table_authorises_or_refuses(string kind, AppAccess access, bool named, string? subject)
    {
        var app = AppOf(access);
        var permissions = Substitute.For<IPermissionService>();
        permissions.CheckAsync(Arg.Any<Principal>(), Permission.UseApps, Arg.Any<ResourceRef?>(), Arg.Any<CancellationToken>()).Returns(named);
        var ana = new Principal(Make.Acme, "user:ana", PrincipalKind.User);
        var caller = kind switch
        {
            "member" => new Caller(CallerKind.Member, ana),
            "builder" => new Caller(CallerKind.Builder, ana),
            "embed" => new Caller(CallerKind.Embed, new Principal(Make.Acme, "embed:shop", PrincipalKind.Service)) { KeyScope = named ? [app.Id] : [Guid.NewGuid()] },
            _ => new Caller(CallerKind.ApiKey, new Principal(Make.Acme, "key:dev-1", PrincipalKind.Service)) { KeyScope = named ? [app.Id] : [] },
        };

        var result = await AppRunner.AuthoriseAsync(caller, app, permissions, Ct);

        if (subject is null)
        {
            result.Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }
        else
        {
            result.Value!.Subject.Should().Be(subject == "app" ? $"app:{app.Id}" : subject);
        }
    }

    [Fact]
    public async Task A_session_belongs_to_its_person_and_a_visitors_to_the_visitor()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var anas = await rig.TurnAsync(app, "Mine.");

        var bo = ChatRig.Member(ChatRig.Bo);
        (await rig.Chat.MessagesAsync(bo, "help", anas.Session, null, 50, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await rig.Chat.TurnAsync(bo, "help", anas.Session, new ChatTurnRequest("Hijack"), Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await rig.Chat.DeleteAsync(bo, "help", anas.Session, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await rig.Chat.ListAsync(bo, "help", null, 50, Ct)).Value!.Items.Should().BeEmpty();
        (await rig.Chat.ListAsync(ChatRig.Member(), "help", null, 50, Ct)).Value!.Items.Should().ContainSingle();

        var shop = await rig.ChatAppAsync("shop", access: AppAccess.Link);
        Caller Visitor(string id) => new(CallerKind.Embed, new Principal(Make.Acme, "embed:shop", PrincipalKind.Service)) { KeyScope = [shop.Id], Visitor = id };
        var first = await rig.TurnAsync(shop, "Hello from v1.", caller: Visitor("v1"));
        (await rig.Sessions.GetAsync(Make.Acme, first.Session, Ct))!.Party.Should().Be(new SessionParty.Visitor("visitor:v1"));
        (await rig.Chat.ListAsync(Visitor("v2"), "shop", null, 50, Ct)).Value!.Items.Should().BeEmpty("another visitor sees none of v1's sessions");
        (await rig.Chat.MessagesAsync(Visitor("v2"), "shop", first.Session, null, 50, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await rig.Chat.MessagesAsync(Visitor("v1"), "shop", first.Session, null, 50, Ct)).Value!.Items.Should().HaveCount(2);
        (await rig.Chat.ListAsync(ChatRig.Member(), "shop", null, 50, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "a link app is not open to members");
    }
}

/// <summary>T9.1: deleting a session removes its transcript, its attachments and their blobs, and the component's session; retention deletes the
/// sessions past the workspace's days as a person's deletion does.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SessionDeletionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_transcript_the_blobs_and_the_components_session_are_gone()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var file = await rig.UploadAsync(app, "a.txt", "text/plain", Encoding.UTF8.GetBytes("only here"));
        var shared = await rig.UploadAsync(app, "b.txt", "text/plain", Encoding.UTF8.GetBytes("in two sessions"));
        var keep = await rig.TurnAsync(app, "Keep me.", attachments: [await rig.UploadAsync(app, "c.txt", "text/plain", Encoding.UTF8.GetBytes("in two sessions"))]);
        var turn = await rig.TurnAsync(app, "Forget me.", attachments: [file, shared]);
        var componentSession = (await rig.Sessions.GetAsync(Make.Acme, turn.Session, Ct))!.ComponentSession!;
        (await rig.Agents.GetRunAsync(AppRunner.AppPrincipal(app), turn.Run, Ct)).Should().NotBeNull();

        (await rig.Chat.DeleteAsync(ChatRig.Member(), "help", turn.Session, Ct)).IsSuccess.Should().BeTrue();

        (await rig.Sessions.GetAsync(Make.Acme, turn.Session, Ct)).Should().BeNull();
        (await rig.CountAsync($"SELECT count(*) FROM prism_studio.messages WHERE session_id = '{turn.Session}'")).Should().Be(0);
        (await rig.CountAsync($"SELECT count(*) FROM prism_studio.attachments WHERE session_id = '{turn.Session}'")).Should().Be(0);
        (await rig.CountAsync($"SELECT count(*) FROM prism_studio.blobs WHERE hash = '{PostgreSqlAttachmentStore.HashOf(Encoding.UTF8.GetBytes("only here"))}'")).Should().Be(0);
        (await rig.CountAsync($"SELECT count(*) FROM prism_studio.blobs WHERE hash = '{PostgreSqlAttachmentStore.HashOf(Encoding.UTF8.GetBytes("in two sessions"))}'"))
            .Should().Be(1, "the other session's attachment still counts the blob");
        (await rig.Agents.GetRunAsync(AppRunner.AppPrincipal(app), turn.Run, Ct)).Should().BeNull("the component's session went with its runs");
        rig.Agents.Operations.Should().ContainSingle(o => o.Component == "prism-agents");
        componentSession.Should().StartWith("ses_");
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, keep.Session, Ct)).Should().HaveCount(2, "another session is untouched");
    }

    [Fact]
    public async Task A_session_a_run_holds_is_not_deleted_and_an_unknown_one_is_not_found()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("triage", "support--triage");
        var waiting = await rig.TurnAsync(app, "Where is my order?");
        (await rig.Chat.DeleteAsync(ChatRig.Member(), "triage", waiting.Session, Ct)).Error!.Code.Should().Be(StudioErrors.SessionBusy);
        await rig.Chat.CancelAsync(ChatRig.Member(), "triage", waiting.Session, Ct);
        await rig.Follower.FollowAsync(new FollowedRun(Make.Acme, waiting.Run, app.Id, waiting.Session), Ct);
        (await rig.Chat.DeleteAsync(ChatRig.Member(), "triage", waiting.Session, Ct)).IsSuccess.Should().BeTrue("a cancelled run released it");
        (await rig.Chat.DeleteAsync(ChatRig.Member(), "triage", Guid.NewGuid(), Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task Retention_deletes_the_sessions_past_the_workspaces_days_and_no_other_and_unbound_uploads_after_a_day()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var old = await rig.TurnAsync(app, "Old.");
        var recent = await rig.TurnAsync(app, "Recent.");
        var stray = await rig.UploadAsync(app, "stray.txt", "text/plain", [9]);
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                $"UPDATE prism_studio.sessions SET last_activity_at = now() - interval '40 days' WHERE id = '{old.Session}'; UPDATE prism_studio.attachments SET created_at = now() - interval '2 days' WHERE id = '{stray}'",
                connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        (await rig.Retention.RunOnceAsync(Ct)).Should().Be(0, "a workspace without a retention keeps its sessions");
        await rig.Conversations.SetRetentionAsync(Make.Acme, 30, null, null, DateTimeOffset.UtcNow, Ct);
        (await rig.Conversations.SessionRetentionAsync(Make.Acme, Ct)).Should().Be(TimeSpan.FromDays(30));

        (await rig.Retention.RunOnceAsync(Ct)).Should().Be(1);

        (await rig.Sessions.GetAsync(Make.Acme, old.Session, Ct)).Should().BeNull();
        (await rig.Sessions.GetAsync(Make.Acme, recent.Session, Ct)).Should().NotBeNull();
        (await rig.Attachments.GetAsync(Make.Acme, stray, Ct)).Should().BeNull();
    }
}

/// <summary>T9.1: a session's title is made once, after its first completed turn, by a model call through the model plane recorded under its
/// feature; a failure leaves the first words; a person's title is never replaced; and follow-up questions are suggested where the app asks.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class TitleTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task DrainAsync(ChatRig rig)
    {
        while (await rig.AfterTurn.RunOnceAsync(Ct) > 0)
        {
        }
    }

    [Fact]
    public async Task A_title_is_made_once_and_its_call_is_recorded_under_its_feature_on_the_background_lane()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var chat = new ScriptedChat(() => "\"Where order A-7 is.\"");
        rig.Models.ChatClients = _ => chat;
        var app = await rig.ChatAppAsync("help");
        var turn = await rig.TurnAsync(app, "Where is A-7?");
        await DrainAsync(rig);

        (await rig.Sessions.GetAsync(Make.Acme, turn.Session, Ct))!.Title.Should().Be("Where order A-7 is");
        await rig.TurnAsync(app, "And B-2?", turn.Session);
        await DrainAsync(rig);

        chat.Calls.Should().Be(1, "the title is made once");
        var (By, Target, Feature, Tags) = rig.Models.ChatRequests.Should().ContainSingle().Subject;
        (Feature, Target, Tags.Background, Tags.SessionId, Tags.RunId)
            .Should().Be((AfterTurnWorker.TitleFeature, "default:chat", true, turn.Session.ToString(), turn.Run.Value));
        By.Subject.Should().Be($"app:{app.Id}");
    }

    [Fact]
    public async Task A_failed_call_leaves_the_first_words_and_a_persons_title_is_kept()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var question = "Could you tell me where my order A-7 went after it left the warehouse on Monday morning?";
        var turn = await rig.TurnAsync(app, question);
        await DrainAsync(rig);
        (await rig.Sessions.GetAsync(Make.Acme, turn.Session, Ct))!.Title.Should().Be(question[..60].TrimEnd(), "the fake plane has no chat client");

        var named = await rig.Chat.TurnAsync(ChatRig.Member(), "help", null, new ChatTurnRequest("Hello"), Ct);
        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", named.Value!.Session, "My own name", null, Ct)).IsSuccess.Should().BeTrue();
        await rig.Follower.FollowAsync(new FollowedRun(Make.Acme, named.Value.Run, app.Id, named.Value.Session), Ct);
        rig.Models.ChatClients = _ => new ScriptedChat(() => "A model's title");
        await DrainAsync(rig);
        (await rig.Sessions.GetAsync(Make.Acme, named.Value.Session, Ct))!.Title.Should().Be("My own name");
    }

    [Fact]
    public async Task Follow_up_questions_are_suggested_after_an_answer_where_the_app_asks()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        rig.Models.ChatClients = _ => new ScriptedChat(() => "{\"questions\": [\"When will it arrive?\", \"When will it arrive?\", \"Can I change the address?\", \"Who is the carrier?\", \"Fourth?\"]}");
        var app = await rig.ChatAppAsync("help", settings: new { followUps = true });
        var plain = await rig.ChatAppAsync("plain");
        var turn = await rig.TurnAsync(app, "Where is A-7?");
        var other = await rig.TurnAsync(plain, "Where is A-7?");
        await DrainAsync(rig);

        var answer = (await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct)).Single(m => m.Role == "assistant");
        answer.Suggestions.Should().Equal("When will it arrive?", "Can I change the address?", "Who is the carrier?");
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, other.Session, Ct)).Single(m => m.Role == "assistant").Suggestions.Should().BeEmpty();
        rig.Models.ChatRequests.Count(r => r.Feature == AfterTurnWorker.FollowUpFeature).Should().Be(1);
        AfterTurnWorker.ParseFollowUps("no JSON here").Should().BeEmpty();
        AfterTurnWorker.CleanTitle("Title: \"Order A-7 and its long winding journey across the sea.\"").Should().Be("Order A-7 and its long winding journey across");
    }
}

/// <summary>T9.1: the moved conversation behaviour on the new store: sessions listed pinned first and most recent next, a page at a time; a title
/// renamed and checked; the transcript a page at a time; feedback on an answer set, replaced and taken back, and only on an answer.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ConversationStoreTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sessions_are_listed_pinned_first_then_most_recent_a_page_at_a_time_and_renamed()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var made = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            made.Add((await rig.TurnAsync(app, $"Question {i}")).Session);
        }

        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", made[1], null, true, Ct)).Value!.Pinned.Should().BeTrue();
        var first = (await rig.Chat.ListAsync(ChatRig.Member(), "help", null, 2, Ct)).Value!;
        first.Items.Select(s => s.Session.Id).Should().Equal(made[1], made[4]);
        first.Items.Should().OnlyContain(s => s.State == "idle");
        var second = (await rig.Chat.ListAsync(ChatRig.Member(), "help", first.NextCursor, 2, Ct)).Value!;
        second.Items.Select(s => s.Session.Id).Should().Equal(made[3], made[2]);
        var last = (await rig.Chat.ListAsync(ChatRig.Member(), "help", second.NextCursor, 2, Ct)).Value!;
        last.Items.Select(s => s.Session.Id).Should().Equal(made[0]);
        last.NextCursor.Should().BeNull();

        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", made[0], "  Renamed  ", null, Ct)).Value!.Title.Should().Be("Renamed");
        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", made[0], " ", null, Ct)).Error!.Code.Should().Be("studio.validation");
        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", made[0], new string('t', 257), null, Ct)).Error!.Code.Should().Be("studio.validation");
        (await rig.Chat.ChangeAsync(ChatRig.Member(), "help", made[0], new string('t', 256), null, Ct)).IsSuccess.Should().BeTrue();
        (await rig.Conversations.SetTitleOnceAsync(Make.Acme, made[0], "Automatic", Ct)).Should().BeFalse("a person's title is never replaced");
    }

    [Fact]
    public async Task The_transcript_is_read_oldest_first_a_page_at_a_time_and_feedback_is_kept_on_answers_only()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var app = await rig.ChatAppAsync("help");
        var turn = await rig.TurnAsync(app, "One");
        await rig.TurnAsync(app, "Two", turn.Session);

        var page = (await rig.Chat.MessagesAsync(ChatRig.Member(), "help", turn.Session, null, 3, Ct)).Value!;
        page.Items.Select(m => m.Text).Should().Equal("One", "It shipped on Monday.", "Two");
        var rest = (await rig.Chat.MessagesAsync(ChatRig.Member(), "help", turn.Session, page.NextCursor, 3, Ct)).Value!;
        rest.Items.Select(m => m.Ordinal).Should().Equal(4);
        rest.NextCursor.Should().BeNull();

        var answer = page.Items[1].Id;
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, answer, "up", "  Helpful ", Ct)).Value.Should().Be((answer, (int?)1, (string?)"Helpful"));
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, answer, "down", null, Ct)).IsSuccess.Should().BeTrue();
        var rated = (await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct))[1];
        rated.Feedback.Should().Be(-1);
        rated.FeedbackComment.Should().BeNull();
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, answer, "none", "ignored", Ct)).IsSuccess.Should().BeTrue();
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, turn.Session, Ct))[1].Feedback.Should().BeNull("a rating is taken back");
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, page.Items[0].Id, "up", null, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound, "only an answer is rated");
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, answer, "great", null, Ct)).Error!.Code.Should().Be("studio.validation");
        (await rig.Chat.FeedbackAsync(ChatRig.Member(), "help", turn.Session, answer, "up", new string('c', 2001), Ct)).Error!.Code.Should().Be("studio.validation");
    }
}
