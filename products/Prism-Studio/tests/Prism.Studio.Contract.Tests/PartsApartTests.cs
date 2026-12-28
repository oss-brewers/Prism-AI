using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Host;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Http;
using static Prism.Studio.Contract.Tests.Contract;

namespace Prism.Studio.Contract.Tests;

/// <summary>T12.3, STU-REL-3, STU-PLT-5: the parts run apart. The runtime part (the contract tier's host, which serves the components' APIs), a design
/// part and an apps part, each a host of its own with its own container and every plane of the latter two over HTTP, on one database. With the design
/// part stopped, the apps part stays ready, starts a run, and the run's approval is decided through it until the run completes. In one test process:
/// the same roles as separate processes are the Compose file's (deploy/test/compose.parts-apart.yaml), which the deployment tier of T12.4 runs.</summary>
[Trait("Category", "Contract")]
public sealed class PartsApartTests(InProcessBinding runtime)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<WebApplication> PartAsync(string roles)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        foreach (var (key, value) in new[]
                 {
                     ("Prism:Studio:Host:Roles", roles),
                     ("Prism:Studio:Host:PublicAddress", HttpBinding.Issuer),
                     ("Prism:Studio:Stores:PostgreSql:ConnectionString", runtime.AppConnection),
                     ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime.contract/"),
                     ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime.contract/"),
                     ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime.contract/"),
                 })
        {
            builder.Configuration[key] = value;
        }

        // The planes reach the runtime part's server; registered first, so that the HTTP planes take this handler.
        builder.Services.AddSingleton(new HttpPlaneHandler(runtime.Server.CreateHandler()));
        builder.AddPrismStudioHost();
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        return host;
    }

    [Fact]
    public async Task With_the_design_part_stopped_the_apps_part_stays_ready_and_its_runs_complete()
    {
        var design = await PartAsync("design");
        await using var apps = await PartAsync("apps");
        design.Services.GetRequiredService<IAgentPlane>().Should().BeOfType<HttpAgentPlane>();
        var agents = apps.Services.GetRequiredService<IAgentPlane>();
        agents.Should().BeOfType<HttpAgentPlane>();
        apps.Services.GetService<Prism.Agents.IAgentRunner>().Should().BeNull("the apps part runs no component of its own");

        // The design part stops; nothing of the apps part's work goes through it.
        await design.StopAsync(Ct);
        await design.DisposeAsync();

        using (var ready = await apps.GetTestClient().GetAsync(new Uri("/health/ready/apps", UriKind.Relative), Ct))
        {
            ready.StatusCode.Should().Be(HttpStatusCode.OK, "the apps part needs the runtime part, not the design part");
        }

        var workspace = NewWorkspace();
        await agents.EnsureTenantAsync(Provisioning(workspace), Ct);
        var ana = Member(workspace, WorkspaceRole.Admin, ApproverGroup);
        var run = (await agents.StartRunAsync(ana, new AgentRunStart(Agent, AgentVersion, RunId.New(TimeProvider.System))
        {
            Input = [new ChatMessage(ChatRole.User, "Delete the report.")],
        }, Ct)).Run;
        var waiting = await WaitForAsync(agents, ana, run, "WaitingForApproval", Ct);
        await agents.DecideAsync(ana, run, waiting.Pending[0].Id, new ApprovalDecision(ApprovalVerdict.Approve, ana.Subject), Ct);
        (await WaitForAsync(agents, ana, run, "Completed", Ct)).Output.Should().NotBeNullOrEmpty();
    }
}
