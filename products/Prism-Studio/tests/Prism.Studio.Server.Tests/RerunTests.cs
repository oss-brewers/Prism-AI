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
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.1: <c>POST /runs/{run}/rerun</c> starts a new run with the same input on the version the run had, not the app's live one; a flow
/// is started anew with the context its instance keeps, or taken up from its last checkpoint under its own identifier; only whoever may read the run
/// and start its app may run it again.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RerunTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> StartAsync(ServerRig rig, string app, string text = "Where is my order?", bool dryRun = false)
    {
        var (response, body) = await rig.SendAsync(HttpMethod.Post, $"apps/{app}/runs", body: new { input = new { text, fields = new { orderId = "A-1009" } }, dryRun });
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, body.ToString());
        return body.GetProperty("run").GetProperty("id").GetString()!;
    }

    private static async Task MoveLiveAsync(ServerRig rig, string slug, ArtefactKind kind, string artefact, string version)
    {
        var apps = rig.App.Services.GetRequiredService<IAppStore>();
        var app = (await apps.FindBySlugAsync(ServerRig.Acme, slug, Ct))!;
        app.PublishEntry(new AppEntry(kind, artefact, version), DateTimeOffset.UtcNow);
        await apps.UpdateAsync(app, Ct);
    }

    [Fact]
    public async Task An_agents_run_runs_again_with_its_input_on_the_version_it_had_not_the_live_one()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        rig.Agents.AddAgent(new FakeAgent("support--plain", "v2") { Output = "Version two." });
        var first = await StartAsync(rig, "plain", "Where is order A-1009?", dryRun: true);
        await MoveLiveAsync(rig, "plain", ArtefactKind.Agent, "support--plain", "v2");

        var (accepted, rerun) = await rig.SendAsync(HttpMethod.Post, $"runs/{first}/rerun", body: new { });

        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, rerun.ToString());
        var second = rerun.GetProperty("id").GetString()!;
        second.Should().NotBe(first);
        accepted.Headers.Location!.ToString().Should().EndWith($"/runs/{second}");
        rerun.GetProperty("trigger").GetString().Should().Be("api");
        rerun.GetProperty("app").GetProperty("slug").GetString().Should().Be("plain");
        var start = rig.Agents.StartOf(ServerRig.Acme, new RunId(second))!;
        (start.Agent, start.Version).Should().Be(("support--plain", "v1"), "a rerun runs the artefact the run's link names, not the live one");
        start.Input.Single().Text.Should().Be("Where is order A-1009?");
        start.DryRun.Should().BeTrue("a dry run is run again as a dry run");
        start.Metadata["prism.studio.rerun_of"].Should().Be(first);
        var link = await rig.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, new RunId(second), Ct);
        link!.Artefact.Version.Should().Be("v1");
        link.Session.Should().BeNull("a rerun is a run of its own, not a turn of the conversation");

        var live = await StartAsync(rig, "plain");
        rig.Agents.StartOf(ServerRig.Acme, new RunId(live))!.Version.Should().Be("v2", "a new start runs the live version");
    }

    [Fact]
    public async Task Only_whoever_may_read_the_run_and_start_its_app_runs_it_again()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var mine = await StartAsync(rig, "plain");

        (await rig.SendAsync(HttpMethod.Post, $"runs/{mine}/rerun", ServerRig.Viewer, new { })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a viewer does not see another person's run");
        (await rig.SendAsync(HttpMethod.Post, $"runs/{mine}/rerun", ServerRig.Admin, new { })).Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var (refused, body) = await rig.SendAsync(HttpMethod.Post, $"runs/{mine}/rerun", body: new { fromCheckpoint = true });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, body.ToString());
        body.GetProperty("code").GetString().Should().Be("studio.validation");
    }

    [Fact]
    public async Task A_flow_runs_again_with_its_instances_context_or_from_its_last_checkpoint()
    {
        var flows = new FakeRunPlane()
            .AddWorkflow(new FakeWorkflow("support--intake", "v1") { Result = JsonElement.Parse("""{"text":"one"}""") })
            .AddWorkflow(new FakeWorkflow("support--intake", "v2") { Result = JsonElement.Parse("""{"text":"two"}""") });
        await using var rig = await ServerRig.CreateAsync(postgres, configure: services => services.AddSingleton<IRunPlane>(flows));
        var made = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Flow, "intake", "intake", AppKind.Api,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        made.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--intake", "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(made, Ct);
        var first = await StartAsync(rig, "intake", "Refund A-1009");
        await MoveLiveAsync(rig, "intake", ArtefactKind.Workflow, "support--intake", "v2");
        var links = rig.App.Services.GetRequiredService<IRunLinkStore>();
        var original = (await links.GetAsync(ServerRig.Acme, new RunId(first), Ct))!;

        var (accepted, rerun) = await rig.SendAsync(HttpMethod.Post, $"runs/{first}/rerun", body: new { });
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, rerun.ToString());
        var second = (await links.GetAsync(ServerRig.Acme, new RunId(rerun.GetProperty("id").GetString()!), Ct))!;
        second.ComponentRef.Should().NotBe(original.ComponentRef);
        var instance = (await flows.GetAsync(Principal(), second.ComponentRef, Ct))!;
        (instance.Workflow, instance.Version).Should().Be(("support--intake", "v1"), "a rerun runs the version the run had");
        instance.Context!.Value.GetProperty("query").GetString().Should().Be("Refund A-1009");
        instance.Context.Value.GetProperty("inputs").GetProperty("orderId").GetString().Should().Be("A-1009", "the same input, form fields and all");
        instance.Context.Value.TryGetProperty("session", out _).Should().BeFalse();

        var (taken, resumed) = await rig.SendAsync(HttpMethod.Post, $"runs/{first}/rerun", body: new { fromCheckpoint = true });
        taken.StatusCode.Should().Be(HttpStatusCode.Accepted, resumed.ToString());
        resumed.GetProperty("id").GetString().Should().Be(first, "taken up from its checkpoint, the run goes on under its own identifier");
        (await flows.ReadEventsAsync(Principal(), original.ComponentRef, 0, follow: false, Ct).ToListAsync(Ct)).Should().Contain(e => e.Type == "instance.rerun_requested");

        static Principal Principal() => new(ServerRig.Acme, "user:ana", PrincipalKind.User);
    }
}
