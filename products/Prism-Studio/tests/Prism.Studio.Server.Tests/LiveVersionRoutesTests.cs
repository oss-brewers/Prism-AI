using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.PublishRoutesTests;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>An app over a design with published versions, for the tests of T9.3: Ada, a builder, owns the solution, the design and the app
/// <c>desk</c>; version <c>n</c> of the design runs the fake agent's version <see cref="Entries"/>[n - 1], whose answer is <c>Answer n.</c>, and
/// the first version's agent first asks a question, so that its run waits.</summary>
internal sealed record LiveApp(ServerRig Rig, Browser Ada, Guid AdaId, string Email, string Design, IReadOnlyList<string> Entries)
{
    public const string Acme = "/api/v1/workspaces/acme";

    public const string App = Acme + "/apps/desk";

    public const string Entry = "support--helper";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The design and its versions, and the app <c>desk</c> made for it, live at <paramref name="live"/> when it is given.</summary>
    public static async Task<LiveApp> CreateAsync(ServerRig rig, int versions = 2, int? live = 1)
    {
        var email = $"ada-{Guid.NewGuid():N}@example.com";
        var (ada, adaId) = await SignUpAsync(rig, "Ada", email);
        await MemberAsync(rig, adaId, "builder");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "support", name = "Support" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var design = $"{Acme}/solutions/support/designs/helper";
        var entries = new List<string>();
        for (var number = 1; number <= versions; number++)
        {
            var hash = await SaveAsync(ada, design, Agent($"Help customers, take {number}."));
            var (published, view) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
            published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
            view.GetProperty("version").GetProperty("number").GetInt32().Should().Be(number);
            var entry = view.GetProperty("entry");
            entry.GetProperty("name").GetString().Should().Be(Entry);
            var version = entry.GetProperty("version").GetString()!;
            entries.Add(version);
            rig.Agents.AddAgent(new FakeAgent(Entry, version) { Output = $"Answer {number}.", Question = number == 1 ? "Which order?" : null });
        }

        entries.Should().OnlyHaveUniqueItems("each version runs an artefact of its own");
        var (made, app) = await ada.SendAsync(HttpMethod.Post, $"{Acme}/apps", new { name = "Desk", kind = "api", design = "helper" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, app.ToString());
        app.GetProperty("slug").GetString().Should().Be("desk");
        var made2 = new LiveApp(rig, ada, adaId, email, design, entries);
        if (live is { } number2)
        {
            (await made2.SetLiveAsync(number2)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return made2;
    }

    public Task<(HttpResponseMessage Response, JsonElement Body)> SetLiveAsync(int version, string? reason = null, Browser? by = null, string? ifMatch = null) =>
        (by ?? Ada).SendAsync(HttpMethod.Put, $"{App}/live", reason is null ? new { version } : new { version, reason },
            ifMatch is null ? null : new Dictionary<string, string> { ["If-Match"] = ifMatch });

    /// <summary>Starts a run of the app, in a new session or the one given; its id and session.</summary>
    public async Task<(string Run, Guid Session)> RunAsync(Guid? session = null, Browser? by = null)
    {
        var (started, body) = await (by ?? Ada).SendAsync(HttpMethod.Post, $"{App}/runs", new { input = new { text = "Where is my order?" }, session });
        ((int)started.StatusCode).Should().BeLessThan(300, body.ToString());
        var run = body.GetProperty("run");
        return (run.GetProperty("id").GetString()!, run.GetProperty("sessionId").GetGuid());
    }

    /// <summary>The version of the agent the run was started on in the component.</summary>
    public string AgentVersionOf(string run) => Rig.Agents.StartOf(ServerRig.Acme, new RunId(run))!.Version;

    public async Task<RunLink> LinkAsync(string run) =>
        (await Rig.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, new RunId(run), Ct))!;

    public async Task<JsonElement> AppAsync() => (await Ada.SendAsync(HttpMethod.Get, App)).Body;

    public static async Task<long> CountAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<List<JsonElement>> AuditAsync(ServerRig rig, string action)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT entry::text FROM prism_studio.audit_outbox WHERE entry->>'action' = @a ORDER BY id", connection);
        command.Parameters.AddWithValue("a", action);
        var entries = new List<JsonElement>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            entries.Add(JsonElement.Parse(reader.GetString(0)));
        }

        return entries;
    }

    public static async Task ExecuteAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}

/// <summary>T9.3: the runner reads the live version once, when a run starts, and the link records it: the next run takes a new live version, a run
/// that started before the change completes on the old one, also across a restart, and a session's later turn takes the new one.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LiveVersionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task AnswerAsync(Browser by, string run)
    {
        var (_, view) = await by.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{run}");
        var request = view.GetProperty("waitingFor")[0].GetProperty("requestId").GetString()!;
        var (answered, body) = await by.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/runs/{run}/inputs/{Uri.EscapeDataString(request)}", new { values = new { answer = "A-1009" } });
        answered.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
    }

    [Fact]
    public async Task The_next_run_takes_the_new_version_a_run_in_progress_completes_on_the_old_one_and_a_sessions_later_turn_takes_the_new_one()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);

        var (before, session) = await live.RunAsync();
        live.AgentVersionOf(before).Should().Be(live.Entries[0]);
        (await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{before}")).Body.GetProperty("status").GetString().Should().Be("waiting");

        var (changed, app) = await live.SetLiveAsync(2, "The second take.");
        changed.StatusCode.Should().Be(HttpStatusCode.OK, app.ToString());
        app.GetProperty("liveVersion").GetInt32().Should().Be(2);
        changed.Headers.ETag!.Tag.Should().Be(app.GetProperty("etag").GetString());

        // The next run, in a session of its own, takes version 2.
        var (after, _) = await live.RunAsync();
        live.AgentVersionOf(after).Should().Be(live.Entries[1]);
        (await live.LinkAsync(after)).Version.Should().Be(2);
        (await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{after}")).Body.GetProperty("version").GetInt32().Should().Be(2);

        // The run that started on version 1 completes on it, and says so.
        await AnswerAsync(live.Ada, before);
        var (_, finished) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{before}");
        finished.GetProperty("status").GetString().Should().Be("completed");
        finished.GetProperty("version").GetInt32().Should().Be(1, "a run is reported on the version it started with");
        var link = await live.LinkAsync(before);
        link.Version.Should().Be(1);
        link.Artefact.Version.Should().Be(live.Entries[0]);
        rig.Agents.StartOf(ServerRig.Acme, new RunId(before))!.Metadata["prism.studio.version"].Should().Be("1");

        // The session's later turn, once the turn before it is written (the follower's work), takes version 2.
        await rig.App.Services.GetRequiredService<ISessionStore>().ReleaseAsync(ServerRig.Acme, session, new RunId(before), Ct);
        var (later, same) = await live.RunAsync(session);
        same.Should().Be(session);
        live.AgentVersionOf(later).Should().Be(live.Entries[1]);
        (await live.LinkAsync(later)).Version.Should().Be(2);
    }

    [Fact]
    public async Task A_run_that_started_before_the_change_completes_on_the_old_version_across_a_restart()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);
        var (before, _) = await live.RunAsync();
        (await live.SetLiveAsync(2)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Another host on the same database, as after the first was killed; the component kept the run.
        await using var reopened = await rig.ReopenAsync(services => services.AddSingleton<IAgentPlane>(rig.Agents));
        var (ada, _) = await SignInAsync(reopened, live.Email);
        var (_, waiting) = await ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{before}");
        waiting.GetProperty("version").GetInt32().Should().Be(1, waiting.ToString());
        await AnswerAsync(ada, before);

        var (_, finished) = await ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/runs/{before}");
        finished.GetProperty("status").GetString().Should().Be("completed");
        finished.GetProperty("version").GetInt32().Should().Be(1);
        (await reopened.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, new RunId(before), Ct))!.Artefact.Version.Should().Be(live.Entries[0]);

        var (next, body) = await ada.SendAsync(HttpMethod.Post, $"{LiveApp.App}/runs", new { input = new { text = "And now?" } });
        ((int)next.StatusCode).Should().BeLessThan(300, body.ToString());
        rig.Agents.StartOf(ServerRig.Acme, new RunId(body.GetProperty("run").GetProperty("id").GetString()!))!.Version.Should().Be(live.Entries[1]);
    }
}

/// <summary>T9.3: a roll-back is one call, the same as any change, with an earlier version; the history shows each change.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RollbackTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_roll_back_is_one_call_and_the_history_shows_both_changes()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);
        (await live.SetLiveAsync(2, "The second take.")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (listed, apps) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/apps");
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        var desk = apps.GetProperty("items").EnumerateArray().Single(a => a.GetProperty("slug").GetString() == "desk");
        desk.GetProperty("differs").GetBoolean().Should().BeFalse("version 2 is the latest and live");

        var (rolledBack, app) = await live.SetLiveAsync(1, "Answers got worse.");
        rolledBack.StatusCode.Should().Be(HttpStatusCode.OK, app.ToString());
        app.GetProperty("liveVersion").GetInt32().Should().Be(1);
        app.GetProperty("latestVersion").GetInt32().Should().Be(2);
        app.GetProperty("differs").GetBoolean().Should().BeTrue("an older version is live after the roll-back");

        var (_, history) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history");
        var items = history.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("version").GetInt32()).Should().Equal(1, 2, 1);
        items[0].GetProperty("from").GetInt32().Should().Be(2);
        items[0].GetProperty("reason").GetString().Should().Be("Answers got worse.");
        items[0].GetProperty("by").GetProperty("name").GetString().Should().Be("Ada");
        items[1].GetProperty("from").GetInt32().Should().Be(1);
        items[2].TryGetProperty("from", out _).Should().BeFalse("the app was not live before its first version");

        var (run, _) = await live.RunAsync();
        live.AgentVersionOf(run).Should().Be(live.Entries[0]);

        // The history pages.
        var (_, first) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history?limit=2");
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        var (_, rest) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history?limit=2&cursor={first.GetProperty("nextCursor").GetString()}");
        rest.GetProperty("items").GetArrayLength().Should().Be(1);
        rest.TryGetProperty("nextCursor", out _).Should().BeFalse();
    }
}

/// <summary>T9.3: where the workspace asks for a second approver, a change of a live version answers <c>202</c> and waits in the inbox under
/// <c>st:</c>; the person who asked cannot approve it; an approval applies it, a refusal leaves the live version as it was.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LiveApprovalTests(PostgreSqlFixture postgres)
{
    private const string Inbox = LiveApp.Acme + "/inbox";

    [Fact]
    public async Task With_a_second_approver_the_change_waits_and_the_requester_cannot_approve_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: null);
        var live = await LiveApp.CreateAsync(rig, versions: 3);
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "admin");
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { publishing = new { secondApprover = true } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (asked, change) = await live.SetLiveAsync(2, "The second take.");
        asked.StatusCode.Should().Be(HttpStatusCode.Accepted, change.ToString());
        change.GetProperty("kind").GetString().Should().Be("live");
        change.GetProperty("version").GetInt32().Should().Be(2);
        change.GetProperty("from").GetInt32().Should().Be(1);
        var id = change.GetProperty("inboxItem").GetString()!;
        id.Should().Be($"st:{change.GetProperty("id").GetString()}");
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(1, "a change that waits changes nothing yet");
        var (run, _) = await live.RunAsync();
        live.AgentVersionOf(run).Should().Be(live.Entries[0]);

        var (_, mine) = await live.Ada.SendAsync(HttpMethod.Get, Inbox);
        mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == id).GetProperty("canDecide").GetBoolean().Should().BeFalse();
        var (refused, problem) = await live.Ada.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, problem.ToString());

        var (_, theirs) = await bea.SendAsync(HttpMethod.Get, Inbox);
        var item = theirs.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == id);
        item.GetProperty("kind").GetString().Should().Be("live");
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue();
        item.GetProperty("request").GetProperty("app").GetString().Should().Be("desk");
        item.GetProperty("request").GetProperty("version").GetInt32().Should().Be(2);
        item.GetProperty("request").GetProperty("design").GetString().Should().Be("helper");
        item.GetProperty("request").GetProperty("reason").GetString().Should().Be("The second take.");

        var (approved, decided) = await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" });
        approved.StatusCode.Should().Be(HttpStatusCode.OK, decided.ToString());
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(2);
        (await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict, "a change is decided once");
        var (_, history) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history");
        var last = history.GetProperty("items")[0];
        last.GetProperty("version").GetInt32().Should().Be(2);
        last.GetProperty("by").GetProperty("name").GetString().Should().Be("Ada");
        last.GetProperty("approvedBy").GetProperty("name").GetString().Should().Be("Bea");
        (await LiveApp.AuditAsync(rig, "studio.app.live_changed")).Last().GetProperty("details").GetProperty("approver").GetString().Should().Be($"user:{beaId:D}");

        // A refusal leaves the live version as it was; a newer request withdraws the one before it.
        var (_, first) = await live.SetLiveAsync(3);
        var (_, second) = await live.SetLiveAsync(1);
        (await LiveApp.CountAsync(rig, $"SELECT count(*) FROM prism_studio.app_live_history WHERE id = '{first.GetProperty("id").GetString()}' AND state = 'withdrawn'")).Should().Be(1);
        (await bea.SendAsync(HttpMethod.Get, Inbox)).Body.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("kind").GetString() == "live").Should().Be(1);
        var (rejected, _) = await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{second.GetProperty("inboxItem").GetString()}/decision", new { decision = "reject", comment = "Not now." });
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(2);
        (await LiveApp.AuditAsync(rig, "studio.app.live_refused")).Should().ContainSingle();
        (await bea.SendAsync(HttpMethod.Get, Inbox)).Body.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("id").GetString()!.StartsWith("st:", StringComparison.Ordinal));
    }
}

/// <summary>T9.3: two changes at once: one wins, and the other is told the current state; the history never loses a change.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LiveConcurrencyTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Two_changes_against_the_same_state_one_wins_and_the_other_is_told_the_current_state()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3);
        var etag = (await live.AppAsync()).GetProperty("etag").GetString()!;

        var answers = await Task.WhenAll(live.SetLiveAsync(2, ifMatch: etag), live.SetLiveAsync(3, ifMatch: etag));

        answers.Count(a => a.Response.StatusCode == HttpStatusCode.OK).Should().Be(1);
        var winner = answers.Single(a => a.Response.StatusCode == HttpStatusCode.OK).Body;
        var (Response, Body) = answers.Single(a => a.Response.StatusCode != HttpStatusCode.OK);
        Response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed, Body.ToString());
        Body.GetProperty("code").GetString().Should().Be("studio.app.changed");
        Body.GetProperty("details").GetProperty("liveVersion").GetString().Should().Be(winner.GetProperty("liveVersion").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
        Body.GetProperty("details").GetProperty("etag").GetString().Should().Be(winner.GetProperty("etag").GetString());
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(winner.GetProperty("liveVersion").GetInt32());
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.app_live_history WHERE state = 'applied'")).Should().Be(2, "the first version and the winner");

        // A stale tag is refused at once.
        var (stale, problem) = await live.SetLiveAsync(1, ifMatch: etag);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed, problem.ToString());
    }

    [Fact]
    public async Task Many_changes_at_once_leave_a_history_whose_every_change_starts_from_the_one_before()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => live.SetLiveAsync(2 + (i % 2))));

        answers.Should().OnlyContain(a => a.Response.StatusCode == HttpStatusCode.OK || a.Response.StatusCode == HttpStatusCode.PreconditionFailed);
        var (_, history) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history?limit=200");
        var chain = history.GetProperty("items").EnumerateArray().Reverse().ToList();
        for (var i = 1; i < chain.Count; i++)
        {
            chain[i].GetProperty("from").GetInt32().Should().Be(chain[i - 1].GetProperty("version").GetInt32(), "no change is lost or applied over another");
        }

        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(chain[^1].GetProperty("version").GetInt32());
    }
}

/// <summary>T9.3: the routes of apps: listed with their live and latest versions, made for a design, refused an unknown version and a failed gate,
/// disabled, guarded by their permissions, deleted.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Apps_are_listed_with_their_live_and_latest_versions_and_a_new_app_is_not_live()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, live: null);

        var app = await live.AppAsync();
        app.TryGetProperty("liveVersion", out _).Should().BeFalse("a new app is not live");
        app.GetProperty("latestVersion").GetInt32().Should().Be(2);
        app.GetProperty("differs").GetBoolean().Should().BeTrue();
        app.GetProperty("design").GetProperty("solution").GetString().Should().Be("support");
        app.GetProperty("design").GetProperty("kind").GetString().Should().Be("agent");
        app.GetProperty("enabled").GetBoolean().Should().BeTrue();
        var (notLive, problem) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.App}/runs", new { input = new { text = "x" } });
        notLive.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.app.not_live");

        (await live.SetLiveAsync(2)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, apps) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/apps?limit=200");
        var desk = apps.GetProperty("items").EnumerateArray().Single(a => a.GetProperty("slug").GetString() == "desk");
        desk.GetProperty("liveVersion").GetInt32().Should().Be(2);
        desk.GetProperty("differs").GetBoolean().Should().BeFalse();
        apps.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("slug").GetString()).Should().BeInAscendingOrder();

        // By identifier, by solution/design; an unknown and a refused kind.
        var (byId, made) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Desk by id", kind = "chat", design = app.GetProperty("design").GetProperty("id").GetString() });
        byId.StatusCode.Should().Be(HttpStatusCode.Created, made.ToString());
        made.GetProperty("slug").GetString().Should().Be("desk-by-id");
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { slug = "pathed", name = "Pathed", kind = "api", design = "support/helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (unknown, why) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Nothing", kind = "api", design = "nobody" });
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        why.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("design");
        var (search, noLayer) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Search", kind = "search", design = "helper" });
        (search.StatusCode, noLayer.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, "studio.context.not_installed"), "a deployment without a context layer offers no search app (T10.6)");
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Desk", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the slug is taken");
    }

    [Fact]
    public async Task An_unknown_version_and_a_failed_gate_are_refused_with_their_codes()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);

        var (unknown, problem) = await live.SetLiveAsync(9);
        unknown.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.app.version_unknown");
        (await live.SetLiveAsync(0)).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // An app that names an evaluation set: until a run of the set passes against the version, the gate is shut (the sets arrive in T11.5).
        var set = Guid.CreateVersion7();
        await LiveApp.ExecuteAsync(rig, $"UPDATE prism_studio.apps SET evaluation_gates = ARRAY['{set}']::uuid[] WHERE slug = 'desk'");
        var (gated, refusal) = await live.SetLiveAsync(2);
        gated.StatusCode.Should().Be(HttpStatusCode.Conflict, refusal.ToString());
        refusal.GetProperty("code").GetString().Should().Be("studio.app.gate_failed");
        refusal.GetProperty("details").GetProperty("set").GetString().Should().Be(set.ToString("D"));
        refusal.GetProperty("details").GetProperty("result").GetString().Should().Be("missing");
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(1);
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.app_live_history")).Should().Be(1);
    }

    [Fact]
    public async Task A_disabled_app_starts_nothing_and_each_change_needs_its_permission()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");

        // A viewer sees an app open to members and changes nothing of it.
        (await vic.SendAsync(HttpMethod.Get, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (forbidden, problem) = await live.SetLiveAsync(2, by: vic);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden, problem.ToString());
        problem.GetProperty("details").GetProperty("permission").GetString().Should().Be("app.set_live");
        (await vic.SendAsync(HttpMethod.Patch, LiveApp.App, new { enabled = false })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await vic.SendAsync(HttpMethod.Delete, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await vic.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Mine", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // An app open to named people is hidden from a member who is not one of them.
        var (named, view) = await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { access = "named", name = "Front desk" });
        named.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("name").GetString().Should().Be("Front desk");
        view.GetProperty("access").GetString().Should().Be("named");
        (await vic.SendAsync(HttpMethod.Get, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await vic.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/apps")).Body.GetProperty("items").EnumerateArray().Should().NotContain(a => a.GetProperty("slug").GetString() == "desk");
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { access = "members" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Disabled, it starts nothing, and keeps its live version; enabled again, it runs.
        var (disabled, off) = await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { enabled = false });
        disabled.StatusCode.Should().Be(HttpStatusCode.OK, off.ToString());
        off.GetProperty("enabled").GetBoolean().Should().BeFalse();
        off.GetProperty("liveVersion").GetInt32().Should().Be(1);
        var (refused, why) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.App}/runs", new { input = new { text = "x" } });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        why.GetProperty("code").GetString().Should().Be("studio.app.disabled");
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { enabled = true })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        await live.RunAsync();

        // Deleted, it is gone with its history.
        (await live.Ada.SendAsync(HttpMethod.Delete, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await live.Ada.SendAsync(HttpMethod.Get, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.app_live_history")).Should().Be(0);
    }
}

/// <summary>T9.3: the audit records of apps (L08, section 7): a change of the live version with the old and new versions and who made it, a change
/// that waits, its refusal, a change of access; and the event <c>studio.app.live_changed</c> through the outbox.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppAuditTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Each_change_of_an_app_writes_its_record_and_a_live_change_its_event()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig);
        (await live.SetLiveAsync(2, "The second take.")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var changed = await LiveApp.AuditAsync(rig, "studio.app.live_changed");
        changed.Should().HaveCount(2);
        var record = changed[^1];
        record.GetProperty("actorId").GetString().Should().Be($"user:{live.AdaId:D}");
        record.GetProperty("targetKind").GetString().Should().Be("app");
        record.GetProperty("details").GetProperty("from").GetString().Should().Be("1");
        record.GetProperty("details").GetProperty("to").GetString().Should().Be("2");
        record.GetProperty("details").GetProperty("by").GetString().Should().Be($"user:{live.AdaId:D}");
        changed[0].GetProperty("details").GetProperty("from").GetString().Should().BeEmpty();
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.app.live_changed' AND payload->>'to' = '2' AND payload->>'from' = '1'")).Should().Be(1);
        (await LiveApp.AuditAsync(rig, "studio.app.created")).Should().ContainSingle();

        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { access = "named" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var access = (await LiveApp.AuditAsync(rig, "studio.app.access_changed")).Single();
        access.GetProperty("details").GetProperty("from").GetString().Should().Be("members");
        access.GetProperty("details").GetProperty("to").GetString().Should().Be("named");
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { name = "Renamed" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LiveApp.AuditAsync(rig, "studio.app.access_changed")).Should().ContainSingle("a rename records nothing");
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { enabled = false })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LiveApp.AuditAsync(rig, "studio.app.disabled")).Should().ContainSingle();

        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { publishing = new { secondApprover = true } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.SetLiveAsync(1)).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var requested = (await LiveApp.AuditAsync(rig, "studio.app.live_requested")).Single();
        requested.GetProperty("details").GetProperty("from").GetString().Should().Be("2");
        requested.GetProperty("details").GetProperty("to").GetString().Should().Be("1");

        (await live.Ada.SendAsync(HttpMethod.Delete, LiveApp.App)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await LiveApp.AuditAsync(rig, "studio.app.deleted")).Should().ContainSingle();
        var text = string.Join('\n', (await LiveApp.AuditAsync(rig, "studio.app.live_changed")).Select(e => e.GetRawText()));
        text.Should().NotContain("The second take.", "a reason is a person's text, kept in the history, not in the audit trail");
    }
}
