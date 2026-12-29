using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.5: the gate of T9.3, now real. An app names evaluation sets; its live version cannot be set to a version whose latest run of a named set
/// failed (<c>studio.app.gate_failed</c> with the set and its result) or is missing; it can after a passing run. Each run is the job
/// <c>evaluation-run</c>, its cases test runs through the app runner, graded by their rules. The design of <see cref="LiveApp"/>: version <c>n</c>
/// answers <c>Answer n.</c>, and version 1 first asks a question.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class GateTests(PostgreSqlFixture postgres)
{
    private const string Sets = LiveApp.Acme + "/evaluation-sets";

    private const string Set = Sets + "/desk-answers";

    // Two cases in the component's JSON Lines: the third version's answer, and a run that completes.
    private const string Cases = """
        {"id":"says-three","input":"Where is my order?","expect":{"output":{"contains":["Answer 3"]}}}
        {"id":"completes","input":"Hello.","expect":{"status":"completed","maxSteps":3}}

        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_version_with_a_failed_named_set_cannot_be_made_live_it_can_after_a_passing_run_and_one_never_run_cannot()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3);
        var set = await SetAsync(live);

        var (gated, app) = await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { evaluationGates = new[] { "desk-answers" } });
        gated.StatusCode.Should().Be(HttpStatusCode.OK, app.ToString());
        app.GetProperty("evaluationGates").EnumerateArray().Select(g => g.GetString()).Should().Equal(set);

        // A version never run against the set cannot be made live.
        var (never, missing) = await live.SetLiveAsync(3);
        never.StatusCode.Should().Be(HttpStatusCode.Conflict, missing.ToString());
        missing.GetProperty("code").GetString().Should().Be("studio.app.gate_failed");
        missing.GetProperty("details").GetProperty("result").GetString().Should().Be("missing");

        // A version whose latest run failed cannot: the refusal names the set, the run and its result.
        var failed = await RunAsync(live, 2);
        failed.GetProperty("state").GetString().Should().Be("failed");
        var (refused, problem) = await live.SetLiveAsync(2);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.app.gate_failed");
        var details = problem.GetProperty("details");
        details.GetProperty("set").GetString().Should().Be(set);
        details.GetProperty("run").GetString().Should().Be(failed.GetProperty("id").GetString());
        details.GetProperty("result").GetString().Should().Be("1 of 2 cases passed (50%); 100% required");
        details.GetProperty("version").GetString().Should().Be("2");

        // Case by case: why the case failed, its run, its duration.
        var says = failed.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "says-three");
        (says.GetProperty("outcome").GetString(), says.GetProperty("passed").GetBoolean()).Should().Be(("failed", false));
        says.GetProperty("note").GetString().Should().Contain("\"Answer 3\"").And.Contain("Answer 2.");
        says.GetProperty("output").GetString().Should().Be("Answer 2.");
        says.GetProperty("run").GetString().Should().NotBeNullOrEmpty();
        says.TryGetProperty("durationMs", out _).Should().BeTrue();

        // After a passing run, it can.
        var passed = await RunAsync(live, 3);
        passed.GetProperty("state").GetString().Should().Be("passed", passed.ToString());
        passed.GetProperty("result").GetString().Should().Be("2 of 2 cases passed (100%); 100% required");
        var (made, now) = await live.SetLiveAsync(3);
        made.StatusCode.Should().Be(HttpStatusCode.OK, now.ToString());
        now.GetProperty("liveVersion").GetInt32().Should().Be(3);

        // A gate is changed only by one who may set the live version, and only to sets of the app's design.
        var (unknown, why) = await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { evaluationGates = new[] { "no-such-set" } });
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest, why.ToString());
        (await LiveApp.AuditAsync(rig, "studio.app.gates_changed")).Should().ContainSingle();
        (await RecordsAsync(rig, "studio.evaluation.run_started")).Should().Be(2);
        (await RecordsAsync(rig, "studio.evaluation.set_created")).Should().Be(1);
    }

    [Fact]
    public async Task A_set_an_apps_gate_names_is_not_deleted__and_the_retention_keeps_the_latest_finished_run_of_each_version()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3);
        var set = await SetAsync(live);
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { evaluationGates = new[] { set } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Three runs, all ended long ago: two against version 2 and one against version 3.
        var older = await RunAsync(live, 2);
        var newer = await RunAsync(live, 2);
        var three = await RunAsync(live, 3);
        await LiveApp.ExecuteAsync(rig, "UPDATE prism_studio.evaluation_runs SET started_at = now() - interval '100 days', finished_at = now() - interval '100 days' + (random() * interval '1 second')");
        await LiveApp.ExecuteAsync(rig, $"UPDATE prism_studio.evaluation_runs SET finished_at = now() - interval '99 days' WHERE id = '{newer.GetProperty("id").GetString()}'");

        var retention = rig.App.Services.GetServices<Workspaces.IRetentionParticipant>().Single(p => p.Name == "evaluation");
        (await retention.ApplyAsync(ServerRig.Acme, new Workspaces.RetentionSettings(), DateTimeOffset.UtcNow, Ct)).Should().Be(0, "a workspace without a period for runs keeps them");
        var removed = await retention.ApplyAsync(ServerRig.Acme, new Workspaces.RetentionSettings { RunsDays = 30 }, DateTimeOffset.UtcNow, Ct);

        removed.Should().Be(1, "only the older run of version 2 is neither the latest of its version nor young enough");
        (await LiveApp.CountAsync(rig, $"SELECT count(*) FROM prism_studio.evaluation_runs WHERE id = '{older.GetProperty("id").GetString()}'")).Should().Be(0);
        (await LiveApp.CountAsync(rig, $"SELECT count(*) FROM prism_studio.evaluation_results WHERE run_id = '{older.GetProperty("id").GetString()}'")).Should().Be(0, "its results go with it");
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.evaluation_runs")).Should().Be(2);
        (await live.SetLiveAsync(3)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "the gate still reads version 3's run");
        three.GetProperty("state").GetString().Should().Be("passed");

        // The gate names the set, so it is not deleted; once the gate no longer names it, it is.
        var (refused, problem) = await live.Ada.SendAsync(HttpMethod.Delete, Set);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.evaluation.set_in_use");
        problem.GetProperty("details").GetProperty("apps").GetString().Should().Be("desk");
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { evaluationGates = Array.Empty<string>() })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Ada.SendAsync(HttpMethod.Delete, Set)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.evaluation_runs")).Should().Be(0, "a deleted set takes its runs with it");
    }

    [Fact]
    public async Task The_phase_exit_an_evaluation_set_stops_a_version_that_was_live_from_being_made_live_again()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3, live: 2);
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(2);

        // A set is written and named in the app's gate; version 2, live until now, fails it and version 3 passes it.
        var set = await SetAsync(live);
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { evaluationGates = new[] { set } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var two = await RunAsync(live, 2);
        var three = await RunAsync(live, 3);
        (await live.SetLiveAsync(3)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Rolling back to version 2 is refused: the set stands between that version and its users.
        var (refused, problem) = await live.SetLiveAsync(2, "Roll back.");
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("details").GetProperty("run").GetString().Should().Be(two.GetProperty("id").GetString());
        (await live.AppAsync()).GetProperty("liveVersion").GetInt32().Should().Be(3);

        // The two versions compared case by case: a case that passed and now fails comes first.
        var (_, compared) = await live.Ada.SendAsync(HttpMethod.Get, $"{Set}/comparison?from={three.GetProperty("id").GetString()}&to={two.GetProperty("id").GetString()}");
        var first = compared.GetProperty("cases")[0];
        (first.GetProperty("key").GetString(), first.GetProperty("change").GetString(), first.GetProperty("from").GetBoolean(), first.GetProperty("to").GetBoolean())
            .Should().Be(("says-three", "regressed", true, false));
        compared.GetProperty("cases")[1].GetProperty("change").GetString().Should().Be("unchanged");

        // The set's latest run and its runs, newest first.
        var (_, sets) = await live.Ada.SendAsync(HttpMethod.Get, Sets);
        var listed = sets.GetProperty("items").EnumerateArray().Single();
        (listed.GetProperty("cases").GetInt32(), listed.GetProperty("lastRun").GetProperty("version").GetInt32()).Should().Be((2, 3));
        var (_, runs) = await live.Ada.SendAsync(HttpMethod.Get, $"{Set}/runs");
        runs.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("version").GetInt32()).Should().Equal(3, 2);
    }

    [Fact]
    public async Task A_set_exports_as_it_was_imported_a_run_becomes_a_case_and_only_a_builder_changes_sets()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 3, live: 3);
        await SetAsync(live);

        using var export = new HttpRequestMessage(HttpMethod.Get, $"{Set}/cases:export");
        export.Headers.Add("Cookie", live.Ada.Cookies);
        using var file = await rig.Client.SendAsync(export, Ct);
        file.Content.Headers.ContentType!.MediaType.Should().Be("application/x-ndjson");
        var exported = await file.Content.ReadAsStringAsync(Ct);
        exported.Should().Be(Cases.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n");

        // "Save as a case": a run of the app, its input from the transcript, what is expected as the run did it.
        var (run, _) = await live.RunAsync();
        var (saved, made) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/cases:from-run", new { run, key = "from-chat" });
        saved.StatusCode.Should().Be(HttpStatusCode.Created, made.ToString());
        (made.GetProperty("key").GetString(), made.GetProperty("input").GetString(), made.GetProperty("sourceRun").GetString()).Should().Be(("from-chat", "Where is my order?", run));
        made.GetProperty("expect").GetProperty("status").GetString().Should().Be("completed");

        // With the builder's correction of what was expected; a key the set has is refused.
        var (corrected, again) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/cases:from-run", new { run, key = "corrected", expect = new { output = new { contains = new[] { "Answer 3" } } } });
        corrected.StatusCode.Should().Be(HttpStatusCode.Created, again.ToString());
        again.GetProperty("expect").GetProperty("output").GetProperty("contains")[0].GetString().Should().Be("Answer 3");
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/cases:from-run", new { run, key = "corrected" })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/cases", new { id = "bad", input = "x", expect = new { outptu = new { } } })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // A viewer reads the sets and changes none of them.
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        (await vic.SendAsync(HttpMethod.Get, Set)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await vic.SendAsync(HttpMethod.Post, $"{Set}/runs", new { version = 3 })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await vic.SendAsync(HttpMethod.Delete, Set)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // A run of a version the design does not have is refused; a queued run cancelled at once is cancelled.
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/runs", new { version = 9 })).Response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (_, started) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/runs", new { version = 3 });
        var (_, cancelled) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/runs/{started.GetProperty("id").GetString()}:cancel");
        cancelled.GetProperty("state").GetString().Should().BeOneOf("cancelled", "running", "passed");
        var ended = await WaitAsync(live, started.GetProperty("id").GetString()!);
        ended.GetProperty("state").GetString().Should().BeOneOf("cancelled", "passed");

        (await live.Ada.SendAsync(HttpMethod.Delete, Set)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RecordsAsync(rig, "studio.evaluation.set_deleted")).Should().Be(1);
        (await RecordsAsync(rig, "studio.evaluation.cases_changed")).Should().Be(3, "an import and two cases saved from a run");
    }

    private static async Task<int> RecordsAsync(ServerRig rig, string action) =>
        (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new Planes.AuditQuery { Limit = 500 }, Ct))
            .Records.Count(r => r.Entry.Action == action);

    // The set over the app's design, with the two cases imported from the component's JSON Lines; its identifier.
    private static async Task<string> SetAsync(LiveApp live)
    {
        var (created, set) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = "Desk answers", design = "support/helper" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, set.ToString());
        set.GetProperty("slug").GetString().Should().Be("desk-answers");
        set.GetProperty("design").GetString().Should().Be("helper");
        var (imported, view) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/cases:import", new { text = Cases });
        imported.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (view.GetProperty("imported").GetInt32(), view.GetProperty("cases").GetInt32()).Should().Be((2, 2));
        return set.GetProperty("id").GetString()!;
    }

    // Starts a run of the set against a version and waits for its end; the run with its results.
    private static async Task<JsonElement> RunAsync(LiveApp live, int version)
    {
        var (started, run) = await live.Ada.SendAsync(HttpMethod.Post, $"{Set}/runs", new { version });
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, run.ToString());
        run.GetProperty("state").GetString().Should().Be("queued");
        run.GetProperty("total").GetInt32().Should().Be(2);
        return await WaitAsync(live, run.GetProperty("id").GetString()!);
    }

    private static async Task<JsonElement> WaitAsync(LiveApp live, string run)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            var (_, view) = await live.Ada.SendAsync(HttpMethod.Get, $"{Set}/runs/{run}");
            if (view.GetProperty("state").GetString() is "passed" or "failed" or "cancelled")
            {
                return view;
            }

            DateTimeOffset.UtcNow.Should().BeBefore(until, $"the run ends: {view}");
            await Task.Delay(100, Ct);
        }
    }
}
