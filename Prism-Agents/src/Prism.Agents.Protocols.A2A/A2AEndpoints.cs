using A2A;
using A2A.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Protocols.A2A;

/// <summary>Serves a governed agent over the Agent-to-Agent protocol on a host's ASP.NET Core application (design 04, section 10.5; ORC-7), with
/// the protocol's own server package and not Microsoft Agent Framework's hosting package for it (the owner's decision of 2026-12-24). The package
/// adds no authentication: the host's schemes authenticate every request, and the host chains its own <c>RequireAuthorization()</c> on the
/// group returned. Every route resolves the tenant from the credential with the host's <c>ITenantResolver</c> and refuses a request with none;
/// each message is a run of the agent through <see cref="IAgentRunner"/>, after the permission gate, so it is governed and audited like a run
/// started in code. The agent's card is served beside the routes, at <c>{path}/.well-known/agent-card.json</c>, behind the same gate.</summary>
public static class A2AEndpoints
{
    /// <summary>The path of the agent's card below the routes' path.</summary>
    public const string AgentCardPath = "/.well-known/agent-card.json";

    /// <summary>Serves the agent over the protocol's JSON-RPC binding: one route, <c>POST {path}</c>, and the agent's card.</summary>
    /// <param name="endpoints">The host's application.</param>
    /// <param name="agent">The agent's name, as it is registered with Prism-Agents.</param>
    /// <param name="path">The routes' path, such as <c>/a2a/support</c>.</param>
    /// <param name="configure">What the card says, and the limits of a message.</param>
    /// <returns>The group of the routes, on which the host chains its authorisation.</returns>
    /// <exception cref="InvalidOperationException">The application has no authentication scheme and is not in the development environment.</exception>
    /// <exception cref="ArgumentException">An option is out of range.</exception>
    public static RouteGroupBuilder MapA2AJsonRpc(this IEndpointRouteBuilder endpoints, string agent, string path, Action<A2AServingOptions>? configure = null) =>
        Map(endpoints, agent, path, configure, ProtocolBindingNames.JsonRpc);

    /// <summary>Serves the agent over the protocol's HTTP+JSON binding: <c>POST {path}/message:send</c>, <c>GET {path}/tasks/{id}</c>,
    /// <c>POST {path}/tasks/{id}:cancel</c> and the protocol's other routes, which answer that they are not offered, and the agent's card.</summary>
    /// <param name="endpoints">The host's application.</param>
    /// <param name="agent">The agent's name, as it is registered with Prism-Agents.</param>
    /// <param name="path">The routes' path, such as <c>/a2a/support</c>.</param>
    /// <param name="configure">What the card says, and the limits of a message.</param>
    /// <returns>The group of the routes, on which the host chains its authorisation.</returns>
    /// <exception cref="InvalidOperationException">The application has no authentication scheme and is not in the development environment.</exception>
    /// <exception cref="ArgumentException">An option is out of range.</exception>
    public static RouteGroupBuilder MapA2AHttpJson(this IEndpointRouteBuilder endpoints, string agent, string path, Action<A2AServingOptions>? configure = null) =>
        Map(endpoints, agent, path, configure, ProtocolBindingNames.HttpJson);

    private static RouteGroupBuilder Map(IEndpointRouteBuilder endpoints, string agent, string path, Action<A2AServingOptions>? configure, string binding)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.Length < 2)
        {
            throw new ArgumentException("The path must start with '/' and name the routes, such as /a2a/support.", nameof(path));
        }

        var options = new A2AServingOptions();
        configure?.Invoke(options);
        options.Validate();
        RequireAuthentication(endpoints.ServiceProvider);

        var group = endpoints.MapGroup(path.TrimEnd('/'));
        var handler = new GovernedA2AHandler(agent, options);
        if (binding == ProtocolBindingNames.JsonRpc)
        {
            group.MapA2A(handler, "/");
        }
        else
        {
            group.MapHttpA2A(handler, "/");
        }

        group.MapGet(AgentCardPath, (HttpContext http) => Results.Json(Card(http, agent, options, binding), A2AJson.Options));
        ((IEndpointConventionBuilder)group).Finally(A2ACall.Gate);
        return group;
    }

    /// <summary>The agent's card: its name, what it does, the address it is served at on this request's host, the binding, and no streaming
    /// and no push notifications.</summary>
    internal static AgentCard Card(HttpContext http, string agent, A2AServingOptions options, string binding)
    {
        var request = http.Request;
        var routes = request.Path.Value is { } served && served.EndsWith(AgentCardPath, StringComparison.Ordinal) ? served[..^AgentCardPath.Length] : request.Path.Value;
        var url = $"{request.Scheme}://{request.Host}{request.PathBase}{routes}";
        return new AgentCard
        {
            Name = options.Name ?? agent,
            Description = options.Description,
            Version = options.Version,
            SupportedInterfaces = [new AgentInterface { Url = url, ProtocolBinding = binding, ProtocolVersion = "1.0" }],
            Capabilities = new AgentCapabilities { Streaming = false, PushNotifications = false, ExtendedAgentCard = false },
            DefaultInputModes = ["text/plain"],
            DefaultOutputModes = ["text/plain"],
            Skills = [new AgentSkill { Id = agent, Name = options.Name ?? agent, Description = options.Description, Tags = ["prism-agents"] }],
        };
    }

    // The package adds no authentication, and refuses to serve an agent on a pipeline that has none, outside development (as MapPrismAgents does).
    private static void RequireAuthentication(IServiceProvider services)
    {
        var schemes = services.GetService<IAuthenticationSchemeProvider>() is null ? 0 : services.GetService<IOptions<AuthenticationOptions>>()?.Value.Schemes.Count() ?? 0;
        if (schemes == 0 && services.GetService<IHostEnvironment>()?.IsDevelopment() != true)
        {
            throw new InvalidOperationException(
                "An agent is not served over the Agent-to-Agent protocol on an application with no authentication: the package adds none of its own. Add the host's scheme with AddAuthentication, or run in the development environment.");
        }
    }
}
