using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Adapters.AgUi;
using PrismRag.Infrastructure.Api;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(AgUiAdapterPlugin))]

namespace PrismRag.Adapters.AgUi;

/// <summary>
/// The AG-UI adapter: every published agent of a workspace answers the AG-UI protocol at
/// <c>/api/v1/agents/{agentId}/ag-ui</c>. A client posts a run (<c>RunAgentInput</c>) and reads the run's events as
/// server-sent events: <c>RUN_STARTED</c>, the answer's <c>TEXT_MESSAGE_START</c>, <c>TEXT_MESSAGE_CONTENT</c> and
/// <c>TEXT_MESSAGE_END</c>, then <c>RUN_FINISHED</c>, or <c>RUN_ERROR</c>. The last user message is the run's query, and
/// each AG-UI run is the caller's run of the agent's published version in a session of its own.
/// </summary>
public sealed class AgUiAdapterPlugin() : PrismRagPluginBase(PluginId, "AG-UI protocol for published agents", PortId.ProtocolAdapter)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "adapters.agui";

    /// <inheritdoc />
    protected override PluginStability Stability => PluginStability.Preview;

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddAGUIServer();
        builder.Services.AddEndpointModule<AgUiEndpoints>();
    }
}

/// <summary>The route of the adapter.</summary>
internal sealed class AgUiEndpoints : IEndpointModule
{
    private const string AgentItem = "PrismRag.Adapters.AgUi.Agent";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapAgentAdapter("ag-ui");

        // After the permission filter, the agent is found before the run starts, so that an agent that is not published is
        // a 404 and not a stream.
        group.MapAGUIServer(string.Empty, Agent).WithName("AgentAgUiRun").RunsAgent().AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (await AdapterRoutes.FindAsync(http, http.RequestAborted).ConfigureAwait(false) is not { } agent)
            {
                return AdapterRoutes.NotPublished(http.Request.RouteValues[AdapterRoutes.AgentRouteValue]?.ToString() ?? string.Empty);
            }

            http.Items[AgentItem] = agent;
            return await next(context).ConfigureAwait(false);
        });
    }

    // The agent the filter found for this request.
    private static AIAgent Agent(HttpContext context) =>
        context.Items[AgentItem] as PublishedAgent ?? throw new InvalidOperationException("The AG-UI route ran without the agent its filter finds.");
}
