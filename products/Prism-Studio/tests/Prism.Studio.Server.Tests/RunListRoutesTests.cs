using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.1, through the HTTP API: <c>GET /runs</c> lists to each caller the runs <c>GET /runs/{run}</c> shows them, joined with the state their
/// component reports, a run whose component no longer has it with what its link holds; its filters are checked; <c>GET /runs/{run}/trace</c>
/// answers the run's record from its component; a run names the design and the version it ran.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunListRoutesTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Start(string text = "Where is my order?") => new { input = new { text } };

    private static async Task<string> StartAsync(ServerRig rig, string app, string key = ServerRig.Builder)
    {
        var (response, body) = await rig.SendAsync(HttpMethod.Post, $"apps/{app}/runs", key, Start());
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, body.ToString());
        return body.GetProperty("run").GetProperty("id").GetString()!;
    }

    private static async Task<string[]> IdsAsync(ServerRig rig, string query = "", string key = ServerRig.Builder)
    {
        var (response, body) = await rig.SendAsync(HttpMethod.Get, "runs" + query, key);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        return [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!)];
    }

    [Fact]
    public async Task Each_caller_lists_the_runs_they_may_read_with_the_state_their_component_reports()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var plain = await StartAsync(rig, "plain");
        var triage = await StartAsync(rig, "triage");
        var viewers = await StartAsync(rig, "plain", ServerRig.Viewer);
        var keyed = await StartAsync(rig, "keyed", ServerRig.Key);

        (await IdsAsync(rig, key: ServerRig.Admin)).Should().Equal(keyed, viewers, triage, plain);
        (await IdsAsync(rig)).Should().Equal(triage, plain);
        (await IdsAsync(rig, key: ServerRig.Viewer)).Should().Equal(viewers);
        (await IdsAsync(rig, key: ServerRig.Key)).Should().Equal(keyed);

        var (_, page) = await rig.SendAsync(HttpMethod.Get, "runs", ServerRig.Admin);
        var byId = page.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetString()!);
        byId[triage].GetProperty("status").GetString().Should().Be("waiting", "the component reports the run waits for an answer");
        byId[plain].GetProperty("status").GetString().Should().Be("completed");
        byId[plain].GetProperty("links").GetProperty("trace").GetString().Should().EndWith($"/runs/{plain}/trace");
        (await IdsAsync(rig, "?status=waiting", ServerRig.Admin)).Should().Equal(triage);
        (await IdsAsync(rig, "?app=triage", ServerRig.Admin)).Should().Equal(triage);
        (await IdsAsync(rig, "?startedBy=me", ServerRig.Viewer)).Should().Equal(viewers);
        (await IdsAsync(rig, "?mode=test", ServerRig.Admin)).Should().BeEmpty();
        (await IdsAsync(rig, "?app=nothing", ServerRig.Admin)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_run_whose_component_no_longer_has_it_is_listed_with_what_its_link_holds()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var appId = await rig.AppIdAsync("plain");
        var links = rig.App.Services.GetRequiredService<IRunLinkStore>();
        foreach (var (run, status) in new[] { ("run_forgotten_open", (string?)null), ("run_forgotten_done", "completed") })
        {
            await links.BeginAsync(new RunLink(new RunId(run), ServerRig.Acme, RunComponent.Agents, run)
            {
                App = appId,
                Design = Guid.CreateVersion7(),
                Artefact = new ArtefactRef(ArtefactKind.Agent, "support--plain", "v1"),
                Mode = RunMode.Live,
                Trigger = RunTrigger.Api,
                StartedByKind = "user",
                StartedBy = "user:ana",
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            }, null, null, Ct);
            if (status is not null)
            {
                await links.FinishAsync(ServerRig.Acme, new RunId(run), status, DateTimeOffset.UtcNow.AddMinutes(-4), 0.25m, Ct);
            }
        }

        var (response, page) = await rig.SendAsync(HttpMethod.Get, "runs");
        response.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var byId = page.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetString()!);
        byId["run_forgotten_done"].GetProperty("status").GetString().Should().Be("completed");
        byId["run_forgotten_done"].GetProperty("usage").GetProperty("cost").GetString().Should().Be("0.250000");
        byId["run_forgotten_open"].GetProperty("status").GetString().Should().Be("queued");
        byId["run_forgotten_open"].GetProperty("app").GetProperty("slug").GetString().Should().Be("plain");

        var (traced, trace) = await rig.SendAsync(HttpMethod.Get, "runs/run_forgotten_done/trace");
        traced.StatusCode.Should().Be(HttpStatusCode.OK, trace.ToString());
        trace.GetProperty("runId").GetString().Should().Be("run_forgotten_done");
        trace.GetProperty("status").GetString().Should().Be("completed");
    }

    [Fact]
    public async Task Pages_follow_their_cursor_and_a_filter_that_is_not_one_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var started = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            started.Add(await StartAsync(rig, "plain"));
        }

        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (_, page) = await rig.SendAsync(HttpMethod.Get, "runs?limit=1" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor)));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!));
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);

        seen.Should().Equal(Enumerable.Reverse(started));
        foreach (var query in new[] { "?limit=0", "?limit=201", "?status=lost", "?status=completed,running", "?mode=all", "?trigger=2" })
        {
            var (refused, body) = await rig.SendAsync(HttpMethod.Get, "runs" + query);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{query}: {body}");
            body.GetProperty("code").GetString().Should().Be("studio.validation");
        }
    }

    [Fact]
    public async Task A_runs_trace_is_read_from_its_component_by_whoever_may_read_the_run()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var triage = await StartAsync(rig, "triage");

        var (ok, trace) = await rig.SendAsync(HttpMethod.Get, $"runs/{triage}/trace");
        ok.StatusCode.Should().Be(HttpStatusCode.OK, trace.ToString());
        trace.GetProperty("component").GetString().Should().Be("agents");
        trace.GetProperty("status").GetString().Should().Be("waiting");
        trace.GetProperty("contentHidden").GetBoolean().Should().BeFalse("the person who started it reads its content");
        trace.GetProperty("steps")[0].GetProperty("runId").GetString().Should().Be(triage);
        (await rig.SendAsync(HttpMethod.Get, $"runs/{triage}/trace", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Get, $"runs/{triage}/trace", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a viewer reads only the runs they started");
        (await rig.SendAsync(HttpMethod.Get, "runs/run_nothing/trace")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_run_names_the_design_and_the_version_it_ran_not_the_apps_live_one()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var plain = await StartAsync(rig, "plain");
        var apps = rig.App.Services.GetRequiredService<IAppStore>();
        var app = (await apps.FindBySlugAsync(ServerRig.Acme, "plain", Ct))!;
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        await apps.UpdateAsync(app, Ct);

        var (_, run) = await rig.SendAsync(HttpMethod.Get, $"runs/{plain}");

        run.GetProperty("design").GetProperty("id").GetString().Should().Be(app.DesignId.ToString());
        run.TryGetProperty("version", out _).Should().BeFalse("an app of the development command runs no design version, whatever its live version is now");
    }
}
