using System.Net;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>T12.4, STU-WSP-9, L11, section 1: the single-workspace mode of the Minimal profile, for one machine. In a container the host listens on
/// every interface, so without the confirmation it refuses to start and names the key; with it, the one workspace is served without sign-in.</summary>
[Trait("Category", "Deployment")]
public sealed class SingleModeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_workspace_without_sign_in_is_refused_outside_loopback_until_confirmed()
    {
        var port = ComposeProject.FreePort();
        await using var project = await ComposeProject.CreateAsync("pst-single", ["deploy/minimal/compose.yaml"], new Dictionary<string, string>
        {
            ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PRISM_STUDIO_TENANCY"] = "Single",
            ["PRISM_STUDIO_SINGLE_WORKSPACE"] = "home",
            ["PRISM_STUDIO_SINGLE_OUTSIDE_LOOPBACK"] = "false",
        }, Ct);

        var (refused, _) = await project.ComposeAsync(Ct, "up", "-d", "--wait", "--wait-timeout", "120");
        refused.Should().NotBe(0, "the host refuses the single mode on every interface without the confirmation");
        (await project.LogsAsync("studio", Ct)).Should().Contain("AllowSingleOutsideLoopback");

        project.Set("PRISM_STUDIO_SINGLE_OUTSIDE_LOOPBACK", "true");
        await project.UpAsync(Ct);
        var address = new Uri($"http://127.0.0.1:{port}");
        (await DeploymentJourney.WaitReadyAsync(address, "/health/ready", Ct)).Should().Be(HttpStatusCode.OK);
        using var anonymous = new HttpClient { BaseAddress = address };
        using var apps = await anonymous.GetAsync(new Uri("/api/v1/workspaces/home/apps", UriKind.Relative), Ct);
        apps.StatusCode.Should().Be(HttpStatusCode.OK, "the one workspace needs no sign-in: " + await apps.Content.ReadAsStringAsync(Ct));
    }
}
