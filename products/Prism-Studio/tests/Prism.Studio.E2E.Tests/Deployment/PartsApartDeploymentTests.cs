using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>T12.3, T12.4, STU-REL-3, STU-PLT-5: the parts apart as containers (deploy/test/compose.parts-apart.yaml): design, apps, runtime, scheduler
/// and channels, each the image prism-studio with one role. With the design part stopped, the apps part stays ready; an app's run starts through the
/// apps part's routes, waits for its approval, which is decided through the apps part, and completes, with Prism-Agents' run under Studio's run
/// identifier (the decision on the item of T12.3); a schedule created through the apps part fires and its run completes, the runtime building
/// the version it read from the design part's routes while that part was up.</summary>
[Trait("Category", "Deployment")]
public sealed class PartsApartDeploymentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Plan(string name) => JsonSerializer.Serialize(new
    {
        plan = "prism.studio/agent/1",
        name,
        instructions = "Summarise the day.",
        model = new { target = "openai/gpt-test" },
        tools = Array.Empty<object>(),
    });

    [Fact]
    public async Task With_the_design_part_stopped_apps_keep_serving_runs_complete_approvals_are_decided_and_schedules_fire()
    {
        await using var model = await ScriptedModelServer.StartAsync(forContainers: true);
        model.Then(new ScriptedModelServer.Turn("Nothing happened today."),
            new ScriptedModelServer.Turn(null, "cancel_order", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
        var (designPort, appsPort) = (ComposeProject.FreePort(), ComposeProject.FreePort());
        await using var project = await ComposeProject.CreateAsync("pst-apart", ["deploy/test/compose.parts-apart.yaml"], new Dictionary<string, string>
        {
            ["PRISM_STUDIO_DESIGN_PORT"] = designPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PRISM_STUDIO_APPS_PORT"] = appsPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PRISM_STUDIO_TEST_MODEL"] = model.Address.ToString(),
        }, Ct);
        await project.UpAsync(Ct);
        var apps = new Uri($"http://127.0.0.1:{appsPort}");
        await DeploymentJourney.PublishAsync(project, HandPublishedAgentTests.Plan(model), "orders", Ct);
        await DeploymentJourney.PublishAsync(project, Plan("daily--digest"), "digest", Ct);

        // No part of this profile runs the workspace saga: it runs where the Workspaces module and the planes are both in process, and here
        // the design and apps parts reach the planes over HTTP (HostCompositionTests). The workspace the development command created in the
        // state provisioning is made active here, as the saga would.
        await project.SqlAsync("UPDATE prism_studio.workspaces SET state = 'active', state_changed_at = now() WHERE id = 'acme' AND state = 'provisioning'", Ct);

        // A run of each app while the design part is up: the runtime reads each version from the design part's routes, and keeps it.
        using (var key = DeploymentJourney.Client(apps, DeploymentJourney.AppKey))
        {
            var digest = await key.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/apps/digest/runs", UriKind.Relative), new { input = new { text = "What happened?" } }, Ct);
            digest.StatusCode.Should().Be(HttpStatusCode.Accepted, await digest.Content.ReadAsStringAsync(Ct));
            var id = JsonElement.Parse(await digest.Content.ReadAsStringAsync(Ct)).GetProperty("run").GetProperty("id").GetString()!;
            (await DeploymentJourney.WaitForRunAsync(apps, DeploymentJourney.AppKey, id, s => s is "completed" or "failed", Ct)).Should().Be("completed");
        }

        var first = await DeploymentJourney.StartWaitingRunAsync(apps, "orders", Ct);

        // The development command makes API apps; the digest is made a scheduled app here, as the design part's app settings would.
        await project.SqlAsync("UPDATE prism_studio.apps SET kind = 'schedule' WHERE slug = 'digest'", Ct);

        var (stopped, output) = await project.ComposeAsync(Ct, "stop", "design");
        stopped.Should().Be(0, output);
        using (var ready = await new HttpClient { BaseAddress = apps }.GetAsync(new Uri("/health/ready/apps", UriKind.Relative), Ct))
        {
            ready.StatusCode.Should().Be(HttpStatusCode.OK, "the apps part needs the runtime part, not the design part");
        }

        // The approval is decided through the apps part, and the run completes in the runtime part.
        await DeploymentJourney.DecideAndCompleteAsync(apps, first, Ct);
        model.Cancelled.Should().Equal("A-1009");

        // Over HTTP, Prism-Agents' run is under Studio's own identifier, so the link Studio recorded names it.
        (await project.SqlAsync($"SELECT count(*) FROM prism_agents.runs WHERE id = '{first}'", Ct)).Should().Be("1");

        // A schedule made through the apps part fires within a minute, and its run completes; the design part is still stopped.
        using var member = DeploymentJourney.Client(apps, DeploymentJourney.MemberKey);
        var schedule = await member.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/apps/digest/schedules", UriKind.Relative),
            new { cron = "* * * * *", timeZone = "UTC", input = new { text = "What happened today?" } }, Ct);
        schedule.IsSuccessStatusCode.Should().BeTrue(await schedule.Content.ReadAsStringAsync(Ct));
        var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
        var fired = "0";
        while (DateTimeOffset.UtcNow < deadline)
        {
            fired = await project.SqlAsync("SELECT count(*) FROM prism_studio.run_links WHERE trigger = 'schedule' AND final_status = 'completed'", Ct);
            if (fired != "0")
            {
                break;
            }

            await Task.Delay(3000, Ct);
        }

        fired.Should().NotBe("0", "a schedule fires while the design part is down" + Environment.NewLine + await project.LogsAsync("apps", Ct));
    }
}
