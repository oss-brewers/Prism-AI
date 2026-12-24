using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Agents.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters;

/// <summary>
/// The conventions of the protocol adapters' routes (WP-10.6): under <c>/api/v1/agents/{agentId}</c>, so that the API's
/// authentication, rate limits, workspace resolution and security headers apply as they do to the run routes; left out
/// of the platform's API description, since the protocol is described by its own specification; readable by whoever may
/// run the agent (a key needs <c>agents:run</c>); and a route that runs the agent counts as inference.
/// </summary>
public static class AdapterRoutes
{
    /// <summary>The scope a key needs to call an adapter: the scope of the run routes.</summary>
    public const string Scope = "agents:run";

    /// <summary>The route value that names the agent.</summary>
    public const string AgentRouteValue = "agentId";

    /// <summary>The group of an agent's adapter routes, <c>/api/v1/agents/{agentId}/&lt;prefix&gt;</c>.</summary>
    public static RouteGroupBuilder MapAgentAdapter(this IEndpointRouteBuilder endpoints, string prefix)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var group = endpoints.MapApiGroup($"agents/{{{AgentRouteValue}}}/{prefix.Trim('/')}", "Agent protocols").Protected();
        group.ExcludeFromDescription();
        return group;
    }

    /// <summary>The route answers whoever may run the agent.</summary>
    public static TBuilder RequireAgentRunner<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequirePermission(Permission.Read, Scope, AgentsResources.Agent);

    /// <summary>The route runs the agent: it counts as inference for the rate limits and the concurrency per workspace.</summary>
    public static TBuilder RunsAgent<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAgentRunner().InClass(EndpointClass.Inference);

    /// <summary>
    /// The published agent the route names, as the caller may run it, or null when it is not published or the caller may
    /// not run it. The permission filter has already answered 404 for an agent the caller cannot see.
    /// </summary>
    public static async Task<PublishedAgent?> FindAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!AgentId.TryParse(context.Request.RouteValues[AgentRouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var completions = context.RequestServices.GetRequiredService<IAgentCompletions>();
        var runnable = (await completions.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(agent => agent.Id == id);
        return runnable is null ? null : new PublishedAgent(runnable.Id, runnable.Name, runnable.Description, completions);
    }

    /// <summary>The answer to a route whose agent is not published or not the caller's to run.</summary>
    public static IResult NotPublished(string agentId) =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Not found",
            detail: $"There is no published agent {agentId} that you may run.",
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [ProblemMapping.CodeExtension] = AgentsErrors.AgentNotFound });
}
