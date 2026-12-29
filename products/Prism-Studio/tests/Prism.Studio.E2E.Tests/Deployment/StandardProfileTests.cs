using System.Net;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>T12.4, STU-PLT-6, STU-REL-5: the Standard profile (deploy/standard/compose.yaml): two studio instances behind the load balancer and two
/// runtime instances, whose planes meet over HTTP. A run of the hand-published agent waits for its approval while each instance of each role is
/// restarted in turn, and while the deployment is upgraded with deploy/upgrade.ps1 (the migrator, runtime, then studio) from the version before
/// (the same images under a second tag: there is no earlier release); the approval is then decided through the load balancer and the run completes,
/// its tool called once; the rollback (studio, then runtime) leaves the deployment ready.</summary>
[Trait("Category", "Deployment")]
public sealed class StandardProfileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_survives_each_instance_restarted_in_turn_and_an_upgrade_and_the_rollback_leaves_the_deployment_ready()
    {
        var (prefix, version) = ComposeProject.Images;
        var previous = version + "-previous";
        foreach (var image in new[] { "prism-studio", "prism-studio-migrator" })
        {
            var (tagged, output) = await ComposeProject.RunAsync("docker", ["tag", $"{prefix}/{image}:{version}", $"{prefix}/{image}:{previous}"], null, null, Ct);
            tagged.Should().Be(0, output);
        }

        try
        {
            await using var model = await ScriptedModelServer.StartAsync(forContainers: true);
            model.Then(new ScriptedModelServer.Turn(null, "cancel_order", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
            var port = ComposeProject.FreePort();
            await using var project = await ComposeProject.CreateAsync("pst-std", ["deploy/standard/compose.yaml"], new Dictionary<string, string>
            {
                ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["PRISM_STUDIO_VERSION"] = previous,
            }, Ct);
            var overlay = DeploymentJourney.Overlay(project.Scratch, model, "studio", "runtime");
            project.AddFile(overlay);
            await project.UpAsync(Ct);
            var address = new Uri($"http://127.0.0.1:{port}");
            (await DeploymentJourney.WaitReadyAsync(address, "/health/ready", Ct)).Should().Be(HttpStatusCode.OK, "the load balancer reaches a ready studio instance");
            await DeploymentJourney.PublishAsync(project, HandPublishedAgentTests.Plan(model), "orders", Ct);
            var run = await DeploymentJourney.StartWaitingRunAsync(address, "orders", Ct);

            // Each instance of each role, stopped and started in turn, with the run waiting: none of its state is in an instance.
            foreach (var container in new[] { "runtime-1", "runtime-2", "studio-1", "studio-2" })
            {
                var (restarted, output) = await project.ContainerAsync("restart", container, Ct);
                restarted.Should().Be(0, output);
                await project.WaitHealthyAsync(container, Ct);
            }

            (await DeploymentJourney.WaitForRunAsync(address, DeploymentJourney.MemberKey, run, s => s == "waiting", Ct)).Should().Be("waiting");

            // The upgrade, in L11's order, with the run still waiting.
            var script = Path.Combine(ComposeProject.ProductRoot, "deploy", "upgrade.ps1");
            var environment = new Dictionary<string, string>
            {
                ["COMPOSE_PROJECT_NAME"] = project.Name,
                ["PRISM_STUDIO_IMAGE_PREFIX"] = prefix,
                ["PRISM_STUDIO_SECRETS"] = Path.Combine(project.Scratch, "secrets").Replace('\\', '/'),
                ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            var (upgraded, upgrade) = await ComposeProject.RunAsync("pwsh", ["-NoProfile", "-File", script, "-Deployment", "standard", "-To", version, "-Overlay", overlay],
                ComposeProject.ProductRoot, environment, Ct);
            upgraded.Should().Be(0, upgrade);
            upgrade.IndexOf("1. the migrator", StringComparison.Ordinal).Should().BeLessThan(upgrade.IndexOf("2. runtime", StringComparison.Ordinal));
            upgrade.IndexOf("2. runtime", StringComparison.Ordinal).Should().BeLessThan(upgrade.IndexOf("3. studio", StringComparison.Ordinal));
            var (_, images) = await ComposeProject.RunAsync("docker", ["inspect", "--format", "{{.Config.Image}}", $"{project.Name}-runtime-1", $"{project.Name}-studio-1"], null, null, Ct);
            images.Should().NotContain(previous).And.Contain($"{prefix}/prism-studio:{version}");

            project.Set("PRISM_STUDIO_VERSION", version);
            await DeploymentJourney.DecideAndCompleteAsync(address, run, Ct);
            model.Cancelled.Should().Equal("A-1009");

            // The rollback: studio first, then runtime, without the migrator; the older hosts accept the schema.
            var (rolledBack, rollback) = await ComposeProject.RunAsync("pwsh",
                ["-NoProfile", "-File", script, "-Deployment", "standard", "-To", previous, "-Rollback", "-Overlay", overlay], ComposeProject.ProductRoot, environment, Ct);
            rolledBack.Should().Be(0, rollback);
            rollback.Should().NotContain("the migrator");
            rollback.IndexOf("1. studio", StringComparison.Ordinal).Should().BeLessThan(rollback.IndexOf("2. runtime", StringComparison.Ordinal));
            project.Set("PRISM_STUDIO_VERSION", previous);
            (await DeploymentJourney.WaitReadyAsync(address, "/health/ready", Ct)).Should().Be(HttpStatusCode.OK);
            (await DeploymentJourney.WaitForRunAsync(address, DeploymentJourney.MemberKey, run, s => s == "completed", Ct)).Should().Be("completed");
        }
        finally
        {
            foreach (var image in new[] { "prism-studio", "prism-studio-migrator" })
            {
                await ComposeProject.RunAsync("docker", ["image", "rm", $"{prefix}/{image}:{previous}"], null, null, CancellationToken.None);
            }
        }
    }
}
