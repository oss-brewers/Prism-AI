using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Apps.Running;
using Prism.Studio.Artefacts;
using Prism.Studio.Kernel;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Server.Tests.PublishRoutesTests;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.6: releases and test publications (L04, sections 7.1 and 9). Designs that name each other are published together in order or not at
/// all; a draft is published as a test, run from the canvas as its builder, and leaves nothing behind once its artefacts expire.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ReleaseAndTestRoutesTests(PostgreSqlFixture postgres)
{
    private const string Support = "/api/v1/workspaces/acme/solutions/support";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Delegating(string instructions, string target, string type = "delegate") => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions, model = "default" } },
            new { id = "d", type, config = new { design = target } },
        },
        edges = new object[] { new { from = "d", to = "agent" } },
    };

    private static async Task<(Browser Ada, Guid AdaId, Dictionary<string, string> Hashes)> ThreeAsync(ServerRig rig)
    {
        var (ada, adaId, billing) = await DesignAsync(rig, design: "billing");
        foreach (var slug in new[] { "triage", "front" })
        {
            (await ada.SendAsync(HttpMethod.Post, $"{Support}/designs", new { slug, name = slug, kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var hashes = new Dictionary<string, string>
        {
            ["billing"] = await SaveAsync(ada, billing, Agent("Answer about invoices.")),
            ["triage"] = await SaveAsync(ada, $"{Support}/designs/triage", Delegating("Sort the question.", "billing")),
            ["front"] = await SaveAsync(ada, $"{Support}/designs/front", Delegating("Greet.", "triage", "handoff")),
        };
        return (ada, adaId, hashes);
    }

    private static object Release(Dictionary<string, string> hashes, params string[] designs) =>
        new { designs = designs.Select(d => new { design = d, draftHash = hashes[d] }).ToArray(), notes = "Together." };

    private static async Task<long> CountAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Three_designs_that_name_each_other_are_published_in_order_in_one_release()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, hashes) = await ThreeAsync(rig);
        (await ada.SendAsync(HttpMethod.Post, $"{Support}/designs/triage:publish", new { draftHash = hashes["triage"] })).Response.StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "alone, triage names a design without a version");

        var (released, view) = await ada.SendAsync(HttpMethod.Post, $"{Support}/releases", Release(hashes, "front", "triage", "billing"));

        released.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        view.GetProperty("number").GetInt32().Should().Be(1);
        view.GetProperty("publications").EnumerateArray().Select(p => p.GetProperty("entry").GetProperty("name").GetString())
            .Should().Equal("support--billing", "support--triage", "support--front");
        view.GetProperty("publications")[1].GetProperty("pins").GetProperty("designs").GetProperty("billing").GetInt32().Should().Be(1, "triage names the version the release gives billing");
        view.GetProperty("unlisted").GetArrayLength().Should().Be(0);
        (await CountAsync(rig, "SELECT count(DISTINCT release_id) FROM prism_studio.design_versions WHERE release_id IS NOT NULL")).Should().Be(1);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(3);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.design.published'")).Should().Be(3);

        // A design the listed ones name that changed and was not listed is named in the answer.
        await SaveAsync(ada, $"{Support}/designs/billing", Agent("Answer about invoices and refunds."));
        var triage = await SaveAsync(ada, $"{Support}/designs/triage", Delegating("Sort the question well.", "billing"));
        var (again, second) = await ada.SendAsync(HttpMethod.Post, $"{Support}/releases", new { designs = new[] { new { design = "triage", draftHash = triage } } });
        again.StatusCode.Should().Be(HttpStatusCode.Created, second.ToString());
        second.GetProperty("number").GetInt32().Should().Be(2);
        second.GetProperty("unlisted").EnumerateArray().Select(u => u.GetString()).Should().Equal("billing");
    }

    [Fact]
    public async Task A_solutions_releases_are_listed_newest_first_with_the_version_each_gave_a_page_at_a_time_to_whoever_reads_the_solution()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, hashes) = await ThreeAsync(rig);
        var (empty, none) = await ada.SendAsync(HttpMethod.Get, $"{Support}/releases");
        empty.StatusCode.Should().Be(HttpStatusCode.OK, none.ToString());
        none.GetProperty("items").GetArrayLength().Should().Be(0);

        (await ada.SendAsync(HttpMethod.Post, $"{Support}/releases", Release(hashes, "front", "triage", "billing"))).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var triage = await SaveAsync(ada, $"{Support}/designs/triage", Delegating("Sort the question well.", "billing"));
        (await ada.SendAsync(HttpMethod.Post, $"{Support}/releases", new { designs = new[] { new { design = "triage", draftHash = triage } } })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);

        var (listed, list) = await ada.SendAsync(HttpMethod.Get, $"{Support}/releases");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, list.ToString());
        var items = list.GetProperty("items").EnumerateArray().ToList();
        items.Select(r => r.GetProperty("number").GetInt32()).Should().Equal(2, 1);
        items[0].GetProperty("publications").EnumerateArray().Select(p => (p.GetProperty("design").GetString(), p.GetProperty("version").GetInt32()))
            .Should().Equal(("triage", 2));
        items[0].TryGetProperty("notes", out _).Should().BeFalse("the second release has no notes");
        items[1].GetProperty("publications").EnumerateArray().Select(p => (p.GetProperty("design").GetString(), p.GetProperty("version").GetInt32()))
            .Should().Equal(("billing", 1), ("front", 1), ("triage", 1));
        items[1].GetProperty("notes").GetString().Should().Be("Together.");
        items[1].GetProperty("publishedBy").GetProperty("id").GetString().Should().Be(adaId.ToString("D"));
        items[1].GetProperty("publishedBy").GetProperty("name").GetString().Should().Be("Ada");
        items[1].GetProperty("id").GetGuid().Should().Be(Guid.Parse((string)(await ScalarAsync(rig, "SELECT id::text FROM prism_studio.releases WHERE number = 1"))!));
        list.TryGetProperty("nextCursor", out _).Should().BeFalse("the last page has no cursor");

        var (first, page) = await ada.SendAsync(HttpMethod.Get, $"{Support}/releases?limit=1");
        page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("number").GetInt32()).Should().Equal(2);
        var cursor = page.GetProperty("nextCursor").GetString();
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, next) = await ada.SendAsync(HttpMethod.Get, $"{Support}/releases?limit=1&cursor={cursor}");
        next.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("number").GetInt32()).Should().Equal(1);
        next.TryGetProperty("nextCursor", out _).Should().BeFalse();

        // Whoever may read the solution reads its releases: a member it is not shared with is told it is not there, a reader is answered.
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        (await vic.SendAsync(HttpMethod.Get, $"{Support}/releases")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a private solution is hidden");
        var solution = (string)(await ScalarAsync(rig, "SELECT id::text FROM prism_studio.solutions WHERE slug = 'support'"))!;
        var (ann, annId) = await SignUpAsync(rig, "Ann");
        await MemberAsync(rig, annId, "admin");
        var (granted, grant) = await ann.SendAsync(HttpMethod.Post, "/api/v1/workspaces/acme/grants",
            new { resourceKind = "solution", resourceId = solution, subjectKind = "user", subjectId = vicId, role = "reader" });
        granted.StatusCode.Should().Be(HttpStatusCode.Created, grant.ToString());
        var (read, readable) = await vic.SendAsync(HttpMethod.Get, $"{Support}/releases");
        read.StatusCode.Should().Be(HttpStatusCode.OK, readable.ToString());
        readable.GetProperty("items").GetArrayLength().Should().Be(2);
        (await ada.SendAsync(HttpMethod.Get, "/api/v1/workspaces/acme/solutions/nowhere/releases")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<object?> ScalarAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task A_failure_in_the_third_design_writes_nothing_and_two_releases_over_the_same_designs_do_not_deadlock()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, hashes) = await ThreeAsync(rig);
        var broken = new
        {
            schemaVersion = "2.0",
            kind = "agent",
            nodes = new object[]
            {
                new { id = "agent", type = "agent", config = new { instructions = "Greet.", model = "default", prompt = "nowhere" } },
                new { id = "d", type = "handoff", config = new { design = "triage" } },
            },
            edges = new object[] { new { from = "d", to = "agent" } },
        };
        var front = await SaveAsync(ada, $"{Support}/designs/front", broken);

        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{Support}/releases", Release(new Dictionary<string, string>(hashes) { ["front"] = front }, "front", "triage", "billing"));

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.publish.unresolved");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.releases")).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts")).Should().Be(0);

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => ada.SendAsync(HttpMethod.Post, $"{Support}/releases", Release(hashes, "triage", "billing"))))
            .WaitAsync(TimeSpan.FromSeconds(60), Ct);
        answers.Should().Contain(a => a.Response.StatusCode == HttpStatusCode.Created);
        answers.Select(a => a.Response.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.Conflict, string.Join(" | ", answers.Select(a => a.Body.ToString())));
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(2, "one release published the two, the other found them published or refused");
    }

    [Fact]
    public async Task A_test_publication_writes_no_version_and_its_artefacts_expire_but_an_unchanged_agents_published_artefact_is_reused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, design) = await DesignAsync(rig);
        var hash = await SaveAsync(ada, design, Agent("Help."));

        var test = await TestAsync(rig, adaId, hash);

        test.Entry.Kind.Should().Be(ArtefactKind.Agent);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts WHERE test_expires_at > now() + interval '55 minutes' AND design_version_id IS NULL")).Should().Be(1);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages")).Should().Be(0, "a test announces nothing");

        // The same draft published: its artefact is the test's, and the version's rows keep the expiry already written. A changed draft's test, then
        // a test of the unchanged published agent, reuses the published artefact, which keeps no expiry and is never swept.
        var other = await SaveAsync(ada, design, Agent("Help more."));
        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = other })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var reused = await TestAsync(rig, adaId, other);
        (await CountAsync(rig, $"SELECT count(*) FROM prism_studio.published_artefacts WHERE version = '{reused.Entry.Version}' AND test_expires_at IS NULL")).Should().Be(1);

        var flow = await DesignAsyncIn(rig, ada, "intake", "flow");
        var flowHash = await SaveAsync(ada, flow, PublishLoadTests.Flow(3, "Step"));
        var flowTest = await TestAsync(rig, adaId, flowHash, "intake");
        flowTest.Entry.Kind.Should().Be(ArtefactKind.Workflow);
        flowTest.Entry.Version.Should().StartWith("0.0.0-test.");
    }

    [Fact]
    public async Task The_sweep_deletes_an_expired_artefact_and_keeps_one_a_waiting_run_runs()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await ExecuteAsync(rig, """
            INSERT INTO prism_studio.published_artefacts (workspace_id, kind, name, version, schema, content, content_hash, published_at, test_expires_at)
            VALUES ('acme', 'agent', 'support--gone', 'v1', 'prism.studio/agent/1', '\x7b7d', repeat('a', 64), now(), now() - interval '1 minute'),
                   ('acme', 'agent', 'support--waiting', 'v1', 'prism.studio/agent/1', '\x7b7d', repeat('a', 64), now(), now() - interval '1 minute'),
                   ('acme', 'agent', 'support--fresh', 'v1', 'prism.studio/agent/1', '\x7b7d', repeat('a', 64), now(), now() + interval '1 hour');
            INSERT INTO prism_studio.run_links (workspace_id, run_id, component, component_ref, design_id, artefact_kind, artefact_name, artefact_version, mode, trigger,
                                                started_by_kind, started_by, started_at)
            VALUES ('acme', 'run_waiting', 'agents', 'run_waiting', gen_random_uuid(), 'agent', 'support--waiting', 'v1', 'test', 'editor', 'user', 'user:ada', now());
            """);

        var deleted = await rig.App.Services.GetRequiredService<ArtefactSweep>().SweepOnceAsync(Ct);

        deleted.Should().Be(1);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts WHERE name IN ('support--waiting', 'support--fresh')")).Should().Be(2);
    }

    [Fact]
    public async Task A_draft_is_run_from_the_canvas_as_its_builder_in_test_mode_and_only_they_read_the_run()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, design) = await DesignAsync(rig);
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "builder");
        var hash = await SaveAsync(ada, design, Agent("Help."));

        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:run", new { draftHash = hash, input = new { text = "" } })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:run", new { draftHash = new string('0', 64), input = new { text = "Hi" } })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft/nodes/agent:run", new { draftHash = hash, input = new { } })).Response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "only a flow's node runs alone");

        var test = await TestAsync(rig, adaId, hash);
        rig.Agents.AddAgent(new FakeAgent(test.Entry.Name, test.Entry.Version));
        var principal = Ada(adaId);
        var started = await rig.App.Services.GetRequiredService<AppRunner>().StartTestAsync(new DesignTestRun(principal, test.Design.Id, test.Entry, "Where is my order?"), Ct);

        started.IsSuccess.Should().BeTrue(started.Error?.Message);
        var start = rig.Agents.StartOf(ServerRig.Acme, started.Value!.Run)!;
        start.Metadata["prism.studio.mode"].Should().Be("test");
        start.Metadata["prism.studio.trigger"].Should().Be("editor");
        var (read, run) = await ada.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/acme/runs/{started.Value.Run.Value}");
        read.StatusCode.Should().Be(HttpStatusCode.OK, run.ToString());
        run.GetProperty("mode").GetString().Should().Be("test");
        run.GetProperty("trigger").GetString().Should().Be("editor");
        (await bea.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/acme/runs/{started.Value.Run.Value}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a test run is its builder's");
    }

    private static Principal Ada(Guid id) =>
        new Principal(ServerRig.Acme, "user:" + id.ToString("D"), PrincipalKind.User).WithPermissions(PermissionMap.For(WorkspaceRole.Builder));

    private static async Task<string> DesignAsyncIn(ServerRig rig, Browser builder, string slug, string kind)
    {
        (await builder.SendAsync(HttpMethod.Post, $"{Support}/designs", new { slug, name = slug, kind })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        return $"{Support}/designs/{slug}";
    }

    private static async Task<TestPublication> TestAsync(ServerRig rig, Guid user, string hash, string design = "helper")
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            var result = await scope.ServiceProvider.GetRequiredService<Publisher>().TestAsync("support", design, hash, Ct);
            result.IsSuccess.Should().BeTrue(result.IsSuccess ? "" : result.Error!.Code + " " + string.Join("; ", result.Error.Fields.Select(f => f.Field + " " + f.Message)));
            return result.Value!;
        }
    }
}
