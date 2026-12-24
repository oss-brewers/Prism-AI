using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Runtime;

/// <summary>Hosts and requests that the tests of WP-1.6 share.</summary>
internal static class RunHosts
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A host whose tenant is the caller's claim "tenant", with an agent that has a destructive tool.
    public static Task<AgentTestHost> MultiTenantAsync(Action<AgentTestHost.Builder>? configure = null)
    {
        var builder = AgentTestHost.Create()
            .WithModels(p =>
            {
                p.AddChatModel("helper");
                p.AddChatModel("blind", capabilities: ModelCapabilities.Streaming | ModelCapabilities.Tools);
            })
            .WithAgent("support", a => a.WithVersion("1").WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                .AddTool(Definition.Agents.Refund, ToolRisk.Destructive))
            .WithAgent("reader", a => a.WithInstructions("You read.").UseModel("scripted/blind"))
            .WithServices(s => s.AddSingleton(TenantResolvers.FromClaim("tenant")))
            .WithServices(s => s.AddSingleton<Prism.Agents.Security.IPermissionAuthorizer>(Tests.Authorization.GrantAllAuthorizer.Instance))
            .Idle();
        configure?.Invoke(builder);
        return builder.BuildAsync(Ct);
    }

    public static ClaimsPrincipal Caller(string tenant) => new(new ClaimsIdentity([new Claim("tenant", tenant)], "test"));

    public static RunRequest Request(string tenant, string text = "Where is my order?", string agent = "support") =>
        new() { Agent = agent, Input = [new ChatMessage(ChatRole.User, text)], Caller = Caller(tenant) };

    public static async Task<IReadOnlyList<RunRecord>> RunsAsync(AgentTestHost host, string tenant) =>
        (await host.Services.GetRequiredService<IRunStore>().ListAsync(new TenantId(tenant), new RunQuery { Limit = 200 }, Ct)).Items;
}
