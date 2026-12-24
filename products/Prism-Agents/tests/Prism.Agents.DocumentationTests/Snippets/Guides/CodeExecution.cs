using Microsoft.Extensions.Hosting;
using Prism.Agents.Sandbox;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/code-execution.md.
internal static class CodeExecution
{
    public static void Container(HostApplicationBuilder builder)
    {
        #region container
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddContainerSandbox(builder.Configuration)
            .AddAgent("analyst", agent => agent
                .WithInstructions("You analyse the user's files by writing Python and running it with execute_code. Save charts as SVG files.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .AddCodeExecution());
        #endregion
    }

    public static void Remote(HostApplicationBuilder builder)
    {
        #region remote
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddRemoteSandbox(builder.Configuration);
        #endregion
    }

    public static void Policy(PrismAgentsBuilder agents)
    {
        #region policy
        agents.AddAgent("analyst", agent => agent
            .WithInstructions("You analyse data with Python.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddCodeExecution(tool => tool.Timeout = TimeSpan.FromMinutes(5))
            .WithSandbox(new SandboxPolicy
            {
                MinimumIsolation = SandboxIsolation.UserSpaceKernel,
                Limits = SandboxLimits.Default with { WallClock = TimeSpan.FromMinutes(4), MemoryBytes = 1024L * 1024 * 1024 },
                NetworkDestinations = [new SandboxDestination("pypi.org", 443)],
            })
            .RequireApproval(rule => rule.ForTool("execute_code").AssignTo("group:data-leads")));
        #endregion
    }
}
