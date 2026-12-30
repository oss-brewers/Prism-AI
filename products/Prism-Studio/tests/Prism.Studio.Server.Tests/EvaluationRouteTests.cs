using System.Net;
using System.Text.Json;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.5: the routes of evaluation sets refuse what the form does not allow, field by field: a set without a name, a design or a slug of its
/// form, a threshold outside 0 to 1, a grader Studio does not know, a slug taken; a change with nothing to change; a case that is not an object, a file
/// that is not the component's, a set past its most cases; a run with neither a version nor a draft, or of a set without cases; and two runs compared
/// that are not runs of the set. What they allow, they do: a set renamed, its threshold and graders changed, a set's file giving its graders, a case
/// deleted, a set exported as one object, a draft run as a test.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class EvaluationRouteTests(PostgreSqlFixture postgres)
{
    private const string Sets = LiveApp.Acme + "/evaluation-sets";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_set_is_refused_field_by_field_and_its_slug_is_made_from_its_name()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: null);

        foreach (var (body, field) in new (object Body, string Field)[]
        {
            (new { design = "support/helper" }, "name"),
            (new { name = new string('n', 201), design = "support/helper" }, "name"),
            (new { name = "Set", design = "helper" }, "design"),
            (new { name = "Set", design = "support/" }, "design"),
            (new { name = "Set", design = "support/helper", slug = "Not A Slug" }, "slug"),
            (new { name = "Set", design = "support/helper", slug = "s" + new string('x', 60) }, "slug"),
            (new { name = "Set", design = "support/helper", minPassRate = 1.5m }, "minPassRate"),
            (new { name = "Set", design = "support/helper", minPassRate = -0.1m }, "minPassRate"),
            (new { name = "Set", design = "support/helper", graders = new[] { "relevance", "taste" } }, "graders"),
        })
        {
            var (refused, problem) = await live.Ada.SendAsync(HttpMethod.Post, Sets, body);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
            problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be(field);
        }

        (await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = "Set", design = "support/nowhere" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The solution and the design given apart; a name that begins with a digit makes a slug that begins with a letter.
        var (made, set) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = " 42 Answers, checked! ", solution = "support", design = "helper", graders = new[] { " Relevance ", "relevance" } });
        made.StatusCode.Should().Be(HttpStatusCode.Created, set.ToString());
        (set.GetProperty("slug").GetString(), set.GetProperty("name").GetString(), set.GetProperty("solution").GetString()).Should().Be(("set-42-answers-checked", "42 Answers, checked!", "support"));
        set.GetProperty("graders").EnumerateArray().Select(g => g.GetString()).Should().Equal("relevance");
        set.GetProperty("minPassRate").GetDecimal().Should().Be(1m);

        var (taken, conflict) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = "Again", slug = "set-42-answers-checked", design = "support/helper" });
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict, conflict.ToString());
        conflict.GetProperty("code").GetString().Should().Be("studio.evaluation.set_exists");

        // A long name makes a slug of at most 60 characters; the sets page by slug.
        var (_, longer) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = string.Join(' ', Enumerable.Repeat("refunds", 12)), design = "support/helper" });
        longer.GetProperty("slug").GetString()!.Length.Should().BeLessThanOrEqualTo(60);
        var (_, first) = await live.Ada.SendAsync(HttpMethod.Get, $"{Sets}?limit=1");
        first.GetProperty("items").GetArrayLength().Should().Be(1);
        var next = first.GetProperty("nextCursor").GetString();
        next.Should().Be("1");
        var (_, second) = await live.Ada.SendAsync(HttpMethod.Get, $"{Sets}?limit=1&cursor={next}");
        second.GetProperty("items")[0].GetProperty("slug").GetString().Should().NotBe(first.GetProperty("items")[0].GetProperty("slug").GetString());

        (await live.Ada.SendAsync(HttpMethod.Get, $"{Sets}/no-such-set")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_set_changes_only_by_what_is_sent_and_its_cases_are_refused_when_they_are_not_the_components()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: null);
        var set = await SetAsync(live);

        // A change with nothing in it, or with a value outside its form, is refused; a viewer changes nothing.
        foreach (var (body, field) in new (object Body, string Field)[]
        {
            (new { }, "name"),
            (new { name = " " }, "name"),
            (new { minPassRate = 2 }, "minPassRate"),
            (new { graders = new[] { "taste" } }, "graders"),
        })
        {
            var (refused, problem) = await live.Ada.SendAsync(HttpMethod.Patch, set, body);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
            problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be(field);
        }

        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        (await vic.SendAsync(HttpMethod.Patch, set, new { name = "Mine" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await live.Ada.SendAsync(HttpMethod.Patch, $"{Sets}/no-such-set", new { name = "Mine" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (renamed, view) = await live.Ada.SendAsync(HttpMethod.Patch, set, new { minPassRate = 0.5m });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (view.GetProperty("name").GetString(), view.GetProperty("minPassRate").GetDecimal()).Should().Be(("Desk answers", 0.5m));
        var (_, changed) = await live.Ada.SendAsync(HttpMethod.Patch, set, new { name = " Desk replies ", graders = new[] { "fluency" } });
        (changed.GetProperty("name").GetString(), changed.GetProperty("minPassRate").GetDecimal()).Should().Be(("Desk replies", 0.5m));
        changed.GetProperty("graders").EnumerateArray().Select(g => g.GetString()).Should().Equal("fluency");
        (await RecordsAsync(rig, "studio.evaluation.set_changed")).Should().HaveCount(2);

        // A case that is not an object, or not of the form, is refused; a file that is not the component's, or empty, is refused.
        var (notObject, why) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases", new[] { 1, 2 });
        notObject.StatusCode.Should().Be(HttpStatusCode.BadRequest, why.ToString());
        why.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("id");
        var (garbled, invalid) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:import", new { text = "this is not a set" });
        garbled.StatusCode.Should().Be(HttpStatusCode.BadRequest, invalid.ToString());
        invalid.GetProperty("code").GetString().Should().Be("studio.evaluation.invalid");
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:import", new { text = "" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Sets}/no-such-set/cases:import", new { text = "{\"cases\": []}" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A set past its most cases is refused, and nothing of the file is added.
        var many = string.Concat(Enumerable.Range(1, 2001).Select(i => $"{{\"id\":\"c{i}\",\"input\":\"Question {i}?\"}}\n"));
        var (full, most) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:import", new { text = many });
        full.StatusCode.Should().Be(HttpStatusCode.BadRequest, most.ToString());
        most.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("cases");

        // The component's set object gives the set its agent and its graders, beside those it had and as the file names them, a grader once whatever its case;
        // with replace, its cases take the set's place.
        var file = """{"name": "ignored", "agent": "support", "graders": ["Fluency", "Relevance"], "cases": [{"id": "only", "input": "Hello."}]}""";
        var (imported, counts) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:import", new { text = file, replace = true });
        imported.StatusCode.Should().Be(HttpStatusCode.OK, counts.ToString());
        (counts.GetProperty("imported").GetInt32(), counts.GetProperty("cases").GetInt32()).Should().Be((1, 1));
        var (_, now) = await live.Ada.SendAsync(HttpMethod.Get, set);
        now.GetProperty("agent").GetString().Should().Be("support");
        now.GetProperty("graders").EnumerateArray().Select(g => g.GetString()).Should().Equal("fluency", "Relevance");

        // Exported as one set object, with its name and graders; a format Studio does not write is refused.
        var (exported, json) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases:export?format=json");
        exported.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        (json.GetProperty("name").GetString(), json.GetProperty("agent").GetString()).Should().Be(("Desk replies", "support"));
        json.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("id").GetString()).Should().Equal("only");
        (await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases:export?format=xml")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Cases page in order; one is deleted, once.
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases", new { id = "second", input = "Bye." })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (_, page) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases?limit=1");
        page.GetProperty("items")[0].GetProperty("key").GetString().Should().Be("only");
        var (_, rest) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases?limit=1&cursor={page.GetProperty("nextCursor").GetString()}");
        rest.GetProperty("items")[0].GetProperty("key").GetString().Should().Be("second");
        (!rest.TryGetProperty("nextCursor", out var end) || end.ValueKind == JsonValueKind.Null).Should().BeTrue("the last page has no next");
        (await live.Ada.SendAsync(HttpMethod.Delete, $"{set}/cases/second")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await live.Ada.SendAsync(HttpMethod.Delete, $"{set}/cases/second")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RecordsAsync(rig, "studio.evaluation.cases_changed")).Should().ContainSingle(e => e.Details!["change"] == "deleted").Which.Details!["case"].Should().Be("second");
    }

    [Fact]
    public async Task A_run_is_refused_without_a_target_or_cases_a_draft_runs_as_a_test_and_runs_compared_are_the_sets()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 2, live: 2);
        var (_, empty) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = "Desk answers", design = "support/helper" });
        var set = $"{Sets}/{empty.GetProperty("slug").GetString()}";

        foreach (var body in new object[] { new { }, new { version = 1, draftHash = "abc" }, new { version = 0 } })
        {
            var (refused, problem) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs", body);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
            problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("version");
        }

        var (none, noCase) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs", new { version = 2 });
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest, noCase.ToString());
        noCase.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("set");
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Sets}/no-such-set/runs", new { version = 2 })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases", new { id = "hello", input = "Hello.", expect = new { status = "completed" } })).Response.StatusCode.Should().Be(HttpStatusCode.Created);

        // "Save as a case" refuses a run it cannot find, a key too long and an expectation not of the form.
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:from-run", new { })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:from-run", new { run = "run_nowhere" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{Sets}/no-such-set/cases:from-run", new { run = "run_nowhere" })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (run, _) = await live.RunAsync();
        var (longKey, keyProblem) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:from-run", new { run, key = new string('k', 201) });
        longKey.StatusCode.Should().Be(HttpStatusCode.BadRequest, keyProblem.ToString());
        keyProblem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("key");
        var (badExpect, expectProblem) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:from-run", new { run, expect = new { maxStep = 3 } });
        badExpect.StatusCode.Should().Be(HttpStatusCode.BadRequest, expectProblem.ToString());
        expectProblem.GetProperty("code").GetString().Should().Be("studio.evaluation.invalid");
        var (saved, made) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases:from-run", new { run, tags = new[] { "chat" } });
        saved.StatusCode.Should().Be(HttpStatusCode.Created, made.ToString());
        (made.GetProperty("key").GetString(), made.GetProperty("tags")[0].GetString()).Should().Be(($"run-{run}", "chat"));

        // A draft that is not the design's is refused; the design's draft runs as a test, and the run says which draft it ran.
        var (stale, staleProblem) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs", new { draftHash = "sha256:" + new string('0', 64) });
        ((int)stale.StatusCode).Should().BeInRange(400, 499, staleProblem.ToString());
        var (_, draft) = await live.Ada.SendAsync(HttpMethod.Get, $"{live.Design}/draft");
        var hash = draft.GetProperty("documentHash").GetString();
        var (started, test) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs", new { draftHash = hash });
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, test.ToString());
        (test.GetProperty("draftHash").GetString(), test.GetProperty("total").GetInt32()).Should().Be((hash, 2));
        (!test.TryGetProperty("version", out var version) || version.ValueKind == JsonValueKind.Null).Should().BeTrue("a draft is run, not a version");
        var testRun = test.GetProperty("id").GetString()!;
        var ended = await WaitAsync(live, set, testRun);
        ended.GetProperty("cases").GetArrayLength().Should().Be(2);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs/{testRun}:cancel")).Response.StatusCode.Should().Be(HttpStatusCode.Accepted, "a run that ended is left as it ended");
        (await RecordsAsync(rig, "studio.evaluation.run_cancelled")).Should().BeEmpty();

        // Runs that are not the set's are not found; two runs compared are named by their identifiers.
        var stranger = Guid.CreateVersion7();
        (await live.Ada.SendAsync(HttpMethod.Get, $"{set}/runs/{stranger}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs/{stranger}:cancel")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (badFrom, fromProblem) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/comparison?from=yesterday&to={testRun}");
        badFrom.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        fromProblem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("from");
        var (_, toProblem) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/comparison?from={testRun}");
        toProblem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("to");
        (await live.Ada.SendAsync(HttpMethod.Get, $"{set}/comparison?from={stranger}&to={testRun}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await live.Ada.SendAsync(HttpMethod.Get, $"{set}/comparison?from={testRun}&to={stranger}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (_, same) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/comparison?from={testRun}&to={testRun}");
        same.GetProperty("cases").EnumerateArray().Should().OnlyContain(c => c.GetProperty("change").GetString() == "unchanged");

        var (_, runs) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/runs?limit=1");
        runs.GetProperty("items").EnumerateArray().Single().GetProperty("draftHash").GetString().Should().Be(hash);
        (await live.Ada.SendAsync(HttpMethod.Get, $"{Sets}/no-such-set/runs")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_case_is_replaced_in_its_place_and_switched_off_and_a_wrong_one_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: null);
        var set = await SetAsync(live);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{set}/cases", new { id = "second", input = "Bye." })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (_, before) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases");
        var id = before.GetProperty("items")[0].GetProperty("id").GetString();

        // The same body as adding, checked the same way; enabled is a boolean; another case's identifier is taken; a case the set has not is not found.
        var (notObject, why) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/first", new[] { 1 });
        notObject.StatusCode.Should().Be(HttpStatusCode.BadRequest, why.ToString());
        var (unknownKey, invalid) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/first", new { id = "first", input = "Hello.", colour = "red" });
        unknownKey.StatusCode.Should().Be(HttpStatusCode.BadRequest, invalid.ToString());
        invalid.GetProperty("code").GetString().Should().Be("studio.evaluation.invalid");
        var (notBoolean, flag) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/first", new { input = "Hello.", enabled = "no" });
        notBoolean.StatusCode.Should().Be(HttpStatusCode.BadRequest, flag.ToString());
        flag.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("enabled");
        var (taken, conflict) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/first", new { id = "second", input = "Hello." });
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict, conflict.ToString());
        conflict.GetProperty("code").GetString().Should().Be("studio.evaluation.case_exists");
        conflict.GetProperty("details").GetProperty("case").GetString().Should().Be("second");
        (await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/nowhere", new { input = "Hello." })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await live.Ada.SendAsync(HttpMethod.Put, $"{Sets}/no-such-set/cases/first", new { input = "Hello." })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        (await vic.SendAsync(HttpMethod.Put, $"{set}/cases/first", new { input = "Mine.", enabled = false })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Replaced in its place: the case keeps its identifier of Studio's and its place in the set; without enabled it runs as it did.
        var (replaced, view) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/first",
            new { id = "greeting", input = "Good morning.", tags = new[] { "smoke" }, expect = new { status = "completed" } });
        replaced.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (view.GetProperty("id").GetString(), view.GetProperty("key").GetString(), view.GetProperty("input").GetString(), view.GetProperty("enabled").GetBoolean())
            .Should().Be((id, "greeting", "Good morning.", true));
        view.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("smoke");
        view.GetProperty("expect").GetProperty("status").GetString().Should().Be("completed");

        // Switched off, by its identifier of Studio's as well as by its key, with the body the list gave; the case stays where it was.
        var (off, disabled) = await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/{id}", new { input = "Good morning.", enabled = false });
        off.StatusCode.Should().Be(HttpStatusCode.OK, disabled.ToString());
        (disabled.GetProperty("key").GetString(), disabled.GetProperty("enabled").GetBoolean()).Should().Be(("greeting", false));
        (!disabled.TryGetProperty("expect", out var gone) || gone.ValueKind == JsonValueKind.Null).Should().BeTrue("a replacement holds what is sent, and no more");
        var (_, listed) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/cases");
        listed.GetProperty("items").EnumerateArray().Select(c => (c.GetProperty("key").GetString(), c.GetProperty("enabled").GetBoolean()))
            .Should().Equal(("greeting", false), ("second", true));

        // A case switched off is not run: with every case off, the set has none to run.
        (await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/second", new { input = "Bye.", enabled = false })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (none, nothing) = await live.Ada.SendAsync(HttpMethod.Post, $"{set}/runs", new { version = 1 });
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest, nothing.ToString());
        nothing.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("set");
        (await live.Ada.SendAsync(HttpMethod.Put, $"{set}/cases/second", new { input = "Bye.", enabled = true })).Body.GetProperty("enabled").GetBoolean().Should().BeTrue();

        var edits = (await RecordsAsync(rig, "studio.evaluation.cases_changed")).Where(e => e.Details!["change"] == "edited").ToList();
        edits.Should().HaveCount(4);
        edits.Select(e => (e.Details!["case"], e.Details!["enabled"])).Should().BeEquivalentTo([("greeting", "true"), ("greeting", "false"), ("second", "false"), ("second", "true")]);
    }

    private static async Task<List<Planes.AuditEntry>> RecordsAsync(ServerRig rig, string action) =>
        [.. (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new Planes.AuditQuery { Limit = 500 }, Ct))
            .Records.Select(r => r.Entry).Where(e => e.Action == action)];

    // The set over the app's design, with one case; its path.
    private static async Task<string> SetAsync(LiveApp live)
    {
        var (created, set) = await live.Ada.SendAsync(HttpMethod.Post, Sets, new { name = "Desk answers", design = "support/helper" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, set.ToString());
        var path = $"{Sets}/{set.GetProperty("slug").GetString()}";
        (await live.Ada.SendAsync(HttpMethod.Post, $"{path}/cases", new { id = "first", input = "Hello." })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        return path;
    }

    private static async Task<JsonElement> WaitAsync(LiveApp live, string set, string run)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            var (_, view) = await live.Ada.SendAsync(HttpMethod.Get, $"{set}/runs/{run}");
            if (view.GetProperty("state").GetString() is "passed" or "failed" or "cancelled")
            {
                return view;
            }

            DateTimeOffset.UtcNow.Should().BeBefore(until, $"the run ends: {view}");
            await Task.Delay(100, Ct);
        }
    }
}
