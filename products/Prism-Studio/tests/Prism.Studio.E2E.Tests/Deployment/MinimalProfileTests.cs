using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>T12.4, STU-PLT-2, STU-PLT-3, STU-PLT-8: the Minimal profile (deploy/minimal/compose.yaml), one command from nothing to a ready product.
/// In Production it starts on a read-only file system as an unprivileged user, serves the web client, encrypts its key ring, writes the first
/// operator's bootstrap code, and a second migration changes nothing; with the journey's overlay, the hand-published agent runs, waits across a
/// restart of the container, and completes; and a backup taken while a run waits, restored into an empty database, resumes the run without
/// repeating the tool call it had made (STU-REL-5).</summary>
[Trait("Category", "Deployment")]
public sealed class MinimalProfileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_minimal_profile_is_ready_in_production_hardened_with_the_client_and_a_protected_key_ring()
    {
        var port = ComposeProject.FreePort();
        await using var project = await ComposeProject.CreateAsync("pst-min", ["deploy/minimal/compose.yaml"],
            new Dictionary<string, string> { ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct);
        await project.UpAsync(Ct);
        var address = new Uri($"http://127.0.0.1:{port}");
        (await DeploymentJourney.WaitReadyAsync(address, "/health/ready", Ct)).Should().Be(HttpStatusCode.OK);

        // The web client is in the image and served with its policy (the item of T13.1).
        using var client = new HttpClient { BaseAddress = address };
        using (var page = await client.GetAsync(new Uri("/", UriKind.Relative), Ct))
        {
            page.StatusCode.Should().Be(HttpStatusCode.OK);
            page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            page.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("frame-ancestors 'none'");
            (await page.Content.ReadAsStringAsync(Ct)).Should().Contain("<div id=\"root\"");
        }

        // Unprivileged, read-only, without capabilities.
        var (_, inspected) = await ComposeProject.RunAsync("docker",
            ["inspect", "--format", "{{.Config.User}} {{.HostConfig.ReadonlyRootfs}} {{.HostConfig.CapDrop}}", $"{project.Name}-studio-1"], null, null, Ct);
        inspected.Trim().Should().Be("app true [ALL]");

        // The first operator's one-time code is in the log; the key ring's keys are encrypted with the deployment's key file.
        (await project.LogsAsync("studio", Ct)).Should().Contain("bootstrap code");
        (await project.SqlAsync("SELECT bool_and(xml LIKE '%encryptedSecret%') FROM prism_studio.host_data_protection_keys", Ct)).Should().Be("t");

        // The hosts' and the management logins exist, and a second migration applies nothing.
        (await project.SqlAsync("SELECT string_agg(rolname, ',' ORDER BY rolname) FROM pg_roles WHERE rolname IN ('prism_app', 'prism_mgmt') AND NOT rolsuper AND NOT rolbypassrls", Ct))
            .Should().Be("prism_app,prism_mgmt");
        var (again, output) = await project.ComposeAsync(Ct, "run", "--rm", "--no-deps", "migrate");
        again.Should().Be(0, output);
        output.Split('\n').Where(l => l.Contains("(prism_", StringComparison.Ordinal)).Should().HaveCount(4).And.OnlyContain(l => l.Contains("up to date", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_hand_published_agent_runs_against_the_minimal_profile_and_waits_across_a_restart()
    {
        await using var model = await ScriptedModelServer.StartAsync(forContainers: true);
        model.Then(new ScriptedModelServer.Turn(null, "cancel_order", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
        var port = ComposeProject.FreePort();
        await using var project = await ComposeProject.CreateAsync("pst-minj", ["deploy/minimal/compose.yaml"],
            new Dictionary<string, string> { ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct);
        project.AddFile(DeploymentJourney.Overlay(project.Scratch, model, "studio"));
        var journey = project;
        await journey.UpAsync(Ct);
        var address = new Uri($"http://127.0.0.1:{port}");
        await DeploymentJourney.PublishAsync(journey, HandPublishedAgentTests.Plan(model), "orders", Ct);

        var run = await DeploymentJourney.StartWaitingRunAsync(address, "orders", Ct);
        model.Cancelled.Should().BeEmpty("the tool waits for its approval");

        // The container is restarted while the run waits: the run is in PostgreSQL, and resumes in the new process.
        var (restarted, output) = await journey.ComposeAsync(Ct, "restart", "studio");
        restarted.Should().Be(0, output);
        await journey.WaitHealthyAsync("studio-1", Ct);

        await DeploymentJourney.DecideAndCompleteAsync(address, run, Ct);
        model.Cancelled.Should().Equal("A-1009");
    }

    [Fact]
    public async Task After_a_restore_the_live_version_builds_and_a_parked_run_resumes_without_repeating_its_recorded_effect()
    {
        await using var model = await ScriptedModelServer.StartAsync(forContainers: true);
        model.Then(new ScriptedModelServer.Turn(null, "lookup_order", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn(null, "cancel_order", """{"id":"A-1009"}"""),
            new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
        var port = ComposeProject.FreePort();
        await using var project = await ComposeProject.CreateAsync("pst-restore", ["deploy/minimal/compose.yaml"],
            new Dictionary<string, string> { ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct);
        project.AddFile(DeploymentJourney.Overlay(project.Scratch, model, "studio"));
        await project.UpAsync(Ct);
        var address = new Uri($"http://127.0.0.1:{port}");

        // The journey's plan with a lookup before the cancellation: the lookup is the effect recorded before the backup.
        var plan = JsonNode.Parse(HandPublishedAgentTests.Plan(model))!;
        plan["tools"]!.AsArray().Insert(0, JsonNode.Parse(JsonSerializer.Serialize(new
        {
            @ref = "orders-lookup",
            hash = "5d3b2e4f1a0c9b8d7e6f5a4b3c2d1e0f9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d",
            source = new { kind = "http", settings = new { method = "GET", url = new Uri(model.Address, "orders/{id}").ToString() } },
            descriptor = new
            {
                name = "lookup_order",
                description = "Looks an order up.",
                parameterSchema = new { type = "object", properties = new { id = new { type = "string" } }, required = new[] { "id" } },
                risk = "ReadOnly",
            },
        })));
        await DeploymentJourney.PublishAsync(project, plan.ToJsonString(), "orders", Ct);
        var run = await DeploymentJourney.StartWaitingRunAsync(address, "orders", Ct);
        model.Lookups.Should().Equal("A-1009");

        // The backup: the database at this point, with the host stopped, as an operator takes it (pg_dump in the database's container).
        (await project.ComposeAsync(Ct, "stop", "studio")).Exit.Should().Be(0);
        var (dumped, dump) = await project.ComposeAsync(Ct, "exec", "-T", "db", "pg_dump", "-U", "prism_owner", "-d", "prism", "-Fc", "-f", "/tmp/prism.dump");
        dumped.Should().Be(0, dump);

        // Lost and restored: the database is dropped, made again empty, and the backup restored into it; the host starts on it.
        await project.SqlAsync("SELECT 1", Ct);
        var (dropped, drop) = await project.ComposeAsync(Ct, "exec", "-T", "db", "psql", "-U", "prism_owner", "-d", "postgres", "-c", "DROP DATABASE prism WITH (FORCE)", "-c", "CREATE DATABASE prism OWNER prism_owner");
        dropped.Should().Be(0, drop);
        var (restored, restore) = await project.ComposeAsync(Ct, "exec", "-T", "db", "pg_restore", "-U", "prism_owner", "-d", "prism", "--exit-on-error", "/tmp/prism.dump");
        restored.Should().Be(0, restore);
        (await project.ComposeAsync(Ct, "start", "studio")).Exit.Should().Be(0);
        await project.WaitHealthyAsync("studio-1", Ct);

        await DeploymentJourney.DecideAndCompleteAsync(address, run, Ct);
        model.Cancelled.Should().Equal("A-1009");
        model.Lookups.Should().Equal(["A-1009"], "the lookup recorded before the backup is not made again");
    }
}
