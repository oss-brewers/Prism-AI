using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>T10.5, the end of a turn whose knowledge retrieved passages (L07, sections 4.1 and 5): the turn's last events come in order (usage, what
/// was retrieved, the citations, a warning for each statement no source supports, the message without its markers, the run's end); Prism-RAG
/// attributes the statements by the passages' handles; a statement it cannot attribute is a warning, never an invented source; without Prism-RAG the
/// markers that name a passage the run was given stand, with a warning.</summary>
public sealed class CitationEventTests
{
    private static readonly RunId Run = new("run_cited");
    private static readonly Principal Ana = new(Make.Acme, "user:ana", PrincipalKind.User);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ComponentEvent E(long sequence, string type, object payload) => new(sequence, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(payload)) { Run = Run };

    private static async IAsyncEnumerable<ComponentEvent> Stream(params ComponentEvent[] events)
    {
        foreach (var item in events)
        {
            await Task.Yield();
            yield return item;
        }
    }

    private static TurnCitation Cited() => new("Leave is twenty-five days a year. The roof has a garden for everyone.",
        JsonElement.Parse("""{"citations":[{"start":0,"end":33,"sources":[1]}],"sources":[{"id":1,"documentName":"Handbook.pdf","binding":"main"}]}"""))
    {
        Warnings = [new CitationWarning("studio.citations.unattributed", "A statement of the answer could not be attributed to a source.") { Start = 34, End = 69 }],
        Retrievals = [new RetrievalGroup(1, "knowledge", [1])],
    };

    private static async Task<List<StudioEvent>> ProjectAsync(bool content)
    {
        var events = new List<StudioEvent>();
        var context = new ProjectionContext
        {
            CanReadContent = content,
            Outcome = _ => ValueTask.FromResult<RunOutcome?>(new RunOutcome("Leave is twenty-five days a year [1]. The roof has a garden for everyone.", null, null) { Citations = Cited() }),
        };
        await foreach (var item in new AgentsEventProjector().Project(Stream(
            E(1, "run.started", new { agentVersion = "v1" }),
            E(2, "step.started", new { agent = "hr--assistant", step = 1 }),
            E(3, "step.completed", new { agent = "hr--assistant", step = 1 }),
            E(4, "run.completed", new { status = "completed", reason = "completed", usage = new { inputTokens = 3 } })), context, Ct))
        {
            events.Add(item);
        }

        return events;
    }

    [Fact]
    public async Task The_turns_last_events_come_in_order_and_the_message_has_no_markers()
    {
        var events = await ProjectAsync(content: true);

        events.Skip(3).Select(e => e.Type).Should().Equal("usage", "retrieval.completed", "citations", "warning", "message.completed", "run.completed");
        events.Skip(3).Select(e => e.Id).Should().Equal("4.0", "4.1", "4.2", "4.3", "4.4", "4.5");
        var retrieval = events.Single(e => e.Type == "retrieval.completed").Data;
        retrieval.GetProperty("origin").GetString().Should().Be("knowledge");
        retrieval.GetProperty("passages").GetInt32().Should().Be(1);
        events.Single(e => e.Type == "citations").Data.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Handbook.pdf");
        var warning = events.Single(e => e.Type == "warning").Data;
        warning.GetProperty("code").GetString().Should().Be("studio.citations.unattributed");
        warning.GetProperty("start").GetInt32().Should().Be(34);
        var message = events.Single(e => e.Type == "message.completed").Data;
        message.GetProperty("text").GetString().Should().Be("Leave is twenty-five days a year. The roof has a garden for everyone.");
        message.GetProperty("citations").GetProperty("citations").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_caller_who_may_not_read_content_sees_what_was_retrieved_and_no_citation()
    {
        var events = await ProjectAsync(content: false);

        events.Skip(3).Select(e => e.Type).Should().Equal("usage", "retrieval.completed", "message.completed", "run.completed");
        events.Single(e => e.Type == "message.completed").Data.TryGetProperty("text", out _).Should().BeFalse();
    }

    private static (FakeContextPlane Plane, InMemoryRunPassages Passages, FakeAgentPlane Agents) Rig()
    {
        var plane = new FakeContextPlane { EnforcePermissions = false }.Bind(Make.Acme, "main");
        var passages = new InMemoryRunPassages();
        var agents = new FakeAgentPlane { EnforcePermissions = false }.Recorded(Make.Acme, new AgentRunRecord(Run, "hr--assistant", "Completed")
        {
            Sources = [new AgentSourceRecord(1, "doc_handbook") { Dataset = "ds_handbook", DocumentName = "Handbook.pdf", Pages = [3], Chunk = "c1", Step = 1, Origin = "knowledge" }],
        }, []);
        return (plane, passages, agents);
    }

    [Fact]
    public async Task An_unattributed_statement_gives_a_warning_not_an_invented_source()
    {
        var (plane, passages, agents) = Rig();
        await passages.AddAsync(Make.Acme, Run, [new RunPassage(1, "main", "c1") { Ref = "handle-1" }], Ct);
        plane.Attribution = request => new CitationResult(
            JsonElement.Parse("""[{"start":0,"end":33,"sources":[1]}]"""),
            JsonElement.Parse("""[{"id":1,"kind":"corpus","chunkId":"c1","document":"doc_handbook","documentName":"Handbook.pdf","dataset":"ds_handbook","pages":[3],"positions":null,"score":0.9,"sourceUrl":null,"text":"Leave is twenty-five days.","ref":"handle-1"}]"""))
        {
            Text = "Leave is twenty-five days a year. The roof has a garden for everyone.",
        };
        var citations = new TurnCitations(passages, plane, agents);

        var turn = await citations.ForAsync(Ana, Run, "Leave is twenty-five days a year [1]. The roof has a garden for everyone.", Ct);

        var asked = plane.Attributions.Should().ContainSingle().Subject;
        asked.Text.Should().Be("Leave is twenty-five days a year [ID:1]. The roof has a garden for everyone.");
        asked.Passages.Should().ContainSingle().Which.GetRawText().Should().Be("""{"id":1,"ref":"handle-1"}""");
        turn!.Text.Should().Be("Leave is twenty-five days a year. The roof has a garden for everyone.");
        var source = turn.Citations.GetProperty("sources").EnumerateArray().Should().ContainSingle().Subject;
        source.GetProperty("binding").GetString().Should().Be("main");
        source.TryGetProperty("ref", out _).Should().BeFalse("a passage's handle is Prism-RAG's, not the client's");
        turn.Citations.GetProperty("citations").EnumerateArray().SelectMany(c => c.GetProperty("sources").EnumerateArray()).Select(n => n.GetInt32()).Should().Equal(1);
        turn.Warnings.Should().ContainSingle().Which.Should().Be(new CitationWarning("studio.citations.unattributed", "A statement of the answer could not be attributed to a source.") { Start = 33, End = 69 });
        turn.Retrievals.Should().BeEquivalentTo([new RetrievalGroup(1, "knowledge", [1])]);

        (await citations.ForAsync(Ana, Run, "Leave is twenty-five days a year [1]. The roof has a garden for everyone.", Ct)).Should().BeSameAs(turn);
        plane.Attributions.Should().HaveCount(1, "the follower and a client's stream share one attribution");
    }

    [Fact]
    public async Task Without_attribution_the_markers_that_name_a_passage_stand_with_a_warning()
    {
        var (plane, passages, agents) = Rig();
        await passages.AddAsync(Make.Acme, Run, [new RunPassage(1, "main", "c1") { Ref = "handle-1" }], Ct);
        plane.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"{member}: down"));

        var turn = await new TurnCitations(passages, plane, agents).ForAsync(Ana, Run, "Leave is twenty-five days a year [1]. Budgets close in March [7].", Ct);

        turn!.Text.Should().Be("Leave is twenty-five days a year. Budgets close in March [7].", "a marker naming no passage the run was given is not a citation");
        var span = turn.Citations.GetProperty("citations").EnumerateArray().Should().ContainSingle().Subject;
        (span.GetProperty("start").GetInt32(), span.GetProperty("end").GetInt32()).Should().Be((0, 32));
        span.GetProperty("sources").EnumerateArray().Select(n => n.GetInt32()).Should().Equal(1);
        turn.Citations.GetProperty("sources")[0].GetProperty("chunkId").GetString().Should().Be("c1");
        turn.Warnings.Should().ContainSingle().Which.Code.Should().Be("studio.citations.unchecked");
    }

    [Fact]
    public async Task A_run_that_retrieved_nothing_has_no_citations_and_asks_nothing()
    {
        var (plane, passages, agents) = Rig();
        var citations = new TurnCitations(passages, plane, agents);

        (await citations.ForAsync(Ana, Run, "Hello [1].", Ct)).Should().BeNull();
        (await citations.ForAsync(Ana, Run, " ", Ct)).Should().BeNull();
        plane.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Local_citations_cover_their_sentence_and_merge_markers_of_one_place()
    {
        var (text, spans) = TurnCitations.Local("First fact.[1][2] Second fact [2].\nThird [9].", new HashSet<int> { 1, 2 });
        text.Should().Be("First fact. Second fact.\nThird [9].");
        spans.Select(s => (s!["start"]!.GetValue<int>(), s["end"]!.GetValue<int>(), string.Join(",", s["sources"]!.AsArray().Select(n => n!.GetValue<int>())))).Should()
            .Equal((0, 11, "1,2"), (12, 23, "2"));
        TurnCitations.Strip("A [1] and [3].", new HashSet<int> { 1 }).Should().Be("A and [3].");
        TurnCitations.Unattributed("Short. A statement long enough to matter here.", JsonElement.Parse("[]")).Should().ContainSingle().Which.Start.Should().Be(6);
        AppScope.Datasets("""{"datasets":["b","a"]}""").Should().Equal("b", "a");
        AppScope.Datasets("{}").Should().BeEmpty();
        AppScope.Datasets("not json").Should().BeEmpty();
        AppScope.Datasets(null).Should().BeEmpty();
        AppScope.Of(["b", "a", "b"]).Should().Be("""{"datasets":["a","b"]}""");
    }
}

/// <summary>T10.5, component: the follower writes the turn of a run whose knowledge retrieved passages with the answer's text without markers and its
/// citations and sources in the transcript's row; and the run's identity, for knowledge at run time, is the person who started it as a reader, or the
/// app with its scope, or its parent's for a child run.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class CitationTranscriptTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_transcripts_row_stores_the_citations_and_sources()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        rig.Agents.AddAgent(new FakeAgent("support--cited", "v1") { Output = "Leave is twenty-five days a year [1]." });
        var app = await rig.LiveAppAsync(agent: "support--cited");
        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("How much leave?")), Ct)).Value;
        var passages = new PostgreSqlRunPassages(rig.Source, TimeProvider.System);
        await passages.AddAsync(Make.Acme, started.Run, [new RunPassage(1, "main", "c1") { Ref = "handle-1" }], Ct);
        var plane = new FakeContextPlane { EnforcePermissions = false }.Bind(Make.Acme, "main");
        plane.Attribution = _ => new CitationResult(JsonElement.Parse("""[{"start":0,"end":32,"sources":[1]}]"""),
            JsonElement.Parse("""[{"id":1,"kind":"corpus","chunkId":"c1","document":"doc_1","documentName":"Handbook.pdf","dataset":"ds_1","pages":[3],"positions":null,"score":0.9,"sourceUrl":null,"text":"Leave.","ref":"handle-1"}]"""))
        {
            Text = "Leave is twenty-five days a year.",
        };
        var follower = new RunFollower(rig.Apps, new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector(), citations: new TurnCitations(passages, plane, rig.Agents)),
            new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System));

        (await follower.FollowAsync(new FollowedRun(Make.Acme, started.Run, app.Id, started.Session), Ct)).Should().Be(FollowOutcome.Ended);

        var answer = (await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session!.Value, Ct)).Single(m => m.Role == "assistant");
        answer.Text.Should().Be("Leave is twenty-five days a year.");
        answer.Citations!.Value.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
        answer.Citations.Value.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Handbook.pdf");
        (await passages.ListAsync(Make.Acme, started.Run, Ct)).Should().ContainSingle().Which.Ref.Should().Be("handle-1");
    }

    [Fact]
    public async Task Retention_deletes_the_passages_of_runs_older_than_the_workspace_keeps_runs()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var passages = new PostgreSqlRunPassages(rig.Source, TimeProvider.System);
        await passages.AddAsync(Make.Acme, new RunId("run_old"), [new RunPassage(1, "main", "c1"), new RunPassage(2, "main", "c2") { Ref = "h2" }], Ct);
        await passages.AddAsync(Make.Acme, new RunId("run_old"), [new RunPassage(1, "main", "other")], Ct);
        (await passages.ListAsync(Make.Acme, new RunId("run_old"), Ct)).Select(p => (p.Number, p.Chunk, p.Ref)).Should().Equal((1, "c1", null), (2, "c2", "h2"));

        var retention = new Chat.AppsRetention(rig.Source, new PostgreSqlAttachmentStore(rig.Source));
        await retention.ApplyAsync(Make.Acme, new Workspaces.RetentionSettings { RunsDays = 30 }, DateTimeOffset.UtcNow.AddDays(31), Ct);

        (await passages.ListAsync(Make.Acme, new RunId("run_old"), Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_runs_identity_is_its_user_its_app_with_its_scope_or_its_parents()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await rig.LiveAppAsync();
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var scope = new NpgsqlCommand("UPDATE prism_studio.apps SET app_principal_scope = '{\"datasets\":[\"ds_a\",\"ds_b\"]}' WHERE id = @id", connection);
            scope.Parameters.AddWithValue("id", app.Id);
            await scope.ExecuteNonQueryAsync(Ct);
        }

        var user = new RunId("run_user");
        var visitor = new RunId("run_visitor");
        await rig.Links.BeginAsync(Make.Link(app, user), null, null, Ct);
        await rig.Links.BeginAsync(Make.Link(app, visitor) with { StartedByKind = "app", StartedBy = $"app:{app.Id}" }, null, null, Ct);
        await new PostgreSqlRunChildren(rig.Source, TimeProvider.System).RecordAsync(Make.Acme, visitor, "run_child", Ct);
        var identities = new RunIdentities(rig.Links, rig.Apps, rig.Source);

        var person = await identities.FindAsync(Make.Acme, user, Ct);
        person!.Principal.Subject.Should().Be("user:ana");
        person.Principal.Kind.Should().Be(PrincipalKind.User);
        person.Principal.Permissions.Should().BeEquivalentTo(RunIdentities.Reader);
        person.Datasets.Should().BeNull("a person's grants in Prism-RAG decide what they read");

        var embedded = await identities.FindAsync(Make.Acme, visitor, Ct);
        embedded!.Principal.Should().Match<Principal>(p => p.Subject == $"app:{app.Id}" && p.Kind == PrincipalKind.App && p.Permissions.Contains("rag.knowledge.read"));
        embedded.Datasets.Should().Equal("ds_a", "ds_b");
        (await identities.FindAsync(Make.Acme, new RunId("run_child"), Ct))!.Datasets.Should().Equal("ds_a", "ds_b");
        (await identities.FindAsync(Make.Acme, new RunId("run_unknown"), Ct)).Should().BeNull();
        (await identities.FindAsync(Make.Globex, user, Ct)).Should().BeNull();
        person.Principal.Groups.Should().BeEmpty("a subject that names no account has no groups");

        // A person in directory groups retrieves with them, so that a Prism-RAG grant to a group applies at run time as it does to a request.
        var bea = Guid.NewGuid();
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand("""
                INSERT INTO prism_studio.users (id, email, display_name, status, email_confirmed, locale, time_zone, theme, failed_sign_ins, created_at, mfa_state)
                    VALUES (@u, 'bea@example.com', 'Bea', 'Active', true, 'en-GB', 'UTC', 'system', 0, now(), '{}');
                INSERT INTO prism_studio.groups (id, display_name, created_at, updated_at) VALUES (@a, 'Support', now(), now()), (@b, 'Billing', now(), now());
                INSERT INTO prism_studio.group_members (group_id, user_id) VALUES (@a, @u), (@b, @u);
                """, connection);
            seed.Parameters.AddWithValue("u", bea);
            seed.Parameters.AddWithValue("a", Guid.NewGuid());
            seed.Parameters.AddWithValue("b", Guid.NewGuid());
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var grouped = new RunId("run_bea");
        await rig.Links.BeginAsync(Make.Link(app, grouped) with { StartedBy = $"user:{bea}" }, null, null, Ct);
        (await identities.FindAsync(Make.Acme, grouped, Ct))!.Principal.Groups.Should().Equal("Billing", "Support");
    }
}
