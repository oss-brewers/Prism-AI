using System.ComponentModel.DataAnnotations;
using A2A;
using A2A.AspNetCore;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Hosting.A2A;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Plugins;
using PrismRag.Adapters.A2A;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Plugins.Sdk;
using A2ASkill = A2A.AgentSkill;

[assembly: PrismRagPlugin(typeof(A2AAdapterPlugin))]

namespace PrismRag.Adapters.A2A;

/// <summary>
/// The settings of <c>adapters.a2a</c>, read from <c>PrismRag:Plugins:Catalogue:adapters.a2a</c>: what the agent cards
/// say about the provider, and how long a client may keep a card.
/// </summary>
public sealed class A2AAdapterOptions
{
    /// <summary>The organisation the agent cards name as the agents' provider.</summary>
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public string ProviderOrganization { get; set; } = "Prism-RAG";

    /// <summary>The address the agent cards give for the provider, an absolute URL; none by default.</summary>
    public Uri? ProviderUrl { get; set; }

    /// <summary>How long, in seconds, a client may keep an agent card before it asks again: 0 to 86,400.</summary>
    [Range(0, 86_400)]
    public int CardMaxAgeSeconds { get; set; } = 300;
}

/// <summary>
/// The Agent-to-Agent adapter (FR-API-021): every published agent of a workspace is an A2A agent at
/// <c>/api/v1/agents/{agentId}/a2a</c>, its card at <c>…/a2a/.well-known/agent-card.json</c>. An external agent
/// discovers it from the card and sends it messages over JSON-RPC (<c>SendMessage</c>, <c>SendStreamingMessage</c>,
/// <c>GetTask</c>, <c>CancelTask</c>); each message is a task, whose answer is its artifact. A task runs as the caller's
/// run of the agent's published version, and the messages of one A2A context continue one session of the caller's.
/// </summary>
public sealed class A2AAdapterPlugin() : PrismRagPluginBase(PluginId, "Agent-to-Agent protocol for published agents", PortId.ProtocolAdapter)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "adapters.a2a";

    /// <inheritdoc />
    protected override PluginStability Stability => PluginStability.Preview;

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(A2AAdapterOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<A2AAdapterState>();
        builder.Services.AddEndpointModule<A2AEndpoints>();
    }
}

/// <summary>
/// What the adapter keeps between requests: the tasks and the sessions of A2A conversations, in memory, each scoped to
/// the caller, the workspace and the agent, so that nobody reads another's task or continues another's session.
/// </summary>
public sealed class A2AAdapterState
{
    /// <summary>The tasks.</summary>
    public ITaskStore Tasks { get; } = new InMemoryTaskStore();

    /// <summary>The sessions of the A2A contexts, each holding the caller's session of the agent.</summary>
    public AgentSessionStore Sessions { get; } = new InMemoryAgentSessionStore();

    /// <summary>The notifier of task updates, which a subscription to a task reads.</summary>
    public ChannelEventNotifier Notifier { get; } = new();
}

/// <summary>The routes of the adapter.</summary>
internal sealed class A2AEndpoints : IEndpointModule
{
    /// <summary>The path of the card under the agent's A2A address.</summary>
    public const string CardPath = "/.well-known/agent-card.json";

    /// <summary>The A2A protocol version the adapter speaks.</summary>
    public const string ProtocolVersion = "1.0";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapAgentAdapter("a2a");
        group.MapGet(CardPath, CardAsync).WithName("GetAgentA2ACard").RequireAgentRunner();
        group.MapPost(string.Empty, JsonRpcAsync).WithName("AgentA2AJsonRpc").RunsAgent();
    }

    /// <summary>The agent card of a published agent: its name and description, its address, streaming, and the bearer scheme it is called with.</summary>
    public static AgentCard Card(PublishedAgent agent, string address, A2AAdapterOptions options)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(options);
        var description = string.IsNullOrWhiteSpace(agent.Description) ? $"The published agent {agent.Name}." : agent.Description;
        return new AgentCard
        {
            Name = agent.Name ?? agent.Id,
            Description = description,
            Version = "1",
            SupportedInterfaces = [new AgentInterface { Url = address, ProtocolBinding = ProtocolBindingNames.JsonRpc, ProtocolVersion = ProtocolVersion }],
            Capabilities = new AgentCapabilities { Streaming = true, PushNotifications = false, ExtendedAgentCard = false },
            Provider = new AgentProvider { Organization = options.ProviderOrganization, Url = options.ProviderUrl?.AbsoluteUri ?? string.Empty },
            Skills = [new A2ASkill { Id = agent.Id, Name = agent.Name ?? agent.Id, Description = description, Tags = ["prismrag", "agent"], InputModes = ["text/plain"], OutputModes = ["text/plain"] }],
            DefaultInputModes = ["text/plain"],
            DefaultOutputModes = ["text/plain"],
            SecuritySchemes = new Dictionary<string, SecurityScheme>(StringComparer.Ordinal)
            {
                ["bearer"] = new SecurityScheme { HttpAuthSecurityScheme = new HttpAuthSecurityScheme { Scheme = "Bearer", Description = "A Prism-RAG API key with the scope agents:run." } },
            },
            SecurityRequirements = [new SecurityRequirement { Schemes = new Dictionary<string, StringList>(StringComparer.Ordinal) { ["bearer"] = new StringList { List = [] } } }],
        };
    }

    // The card of the agent the route names, with the address it is called at.
    private static async Task<IResult> CardAsync(string agentId, HttpContext context, A2AAdapterOptions options)
    {
        if (await AdapterRoutes.FindAsync(context, context.RequestAborted).ConfigureAwait(false) is not { } agent)
        {
            return AdapterRoutes.NotPublished(agentId);
        }

        var request = context.Request;
        var address = $"{request.Scheme}://{request.Host}{request.PathBase}/api/v1/agents/{agentId}/a2a";
        context.Response.Headers.CacheControl = $"private, max-age={options.CardMaxAgeSeconds}";
        return Results.Json(Card(agent, address, options), A2AJsonUtilities.DefaultOptions);
    }

    // A JSON-RPC call of the protocol, answered by a server of the agent for this caller.
    private static async Task<IResult> JsonRpcAsync(string agentId, HttpContext context, A2AAdapterState state, IWorkspaceContext workspace)
    {
        if (await AdapterRoutes.FindAsync(context, context.RequestAborted).ConfigureAwait(false) is not { } agent)
        {
            return AdapterRoutes.NotPublished(agentId);
        }

        // Tasks and sessions are the caller's own, in this workspace, of this agent.
        var owner = $"{workspace.Current}|{workspace.User}|{agentId}";
        var host = new AIHostAgent(agent, state.Sessions, owner);
        var tasks = new IsolationKeyScopedTaskStore(state.Tasks, new FixedIsolationKey(owner), true);
        var loggers = context.RequestServices.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        var server = new A2AServer(
            new PublishedAgentTaskHandler(host),
            tasks,
            state.Notifier,
            loggers.CreateLogger<A2AServer>(),
            new A2AServerOptions { SupportsStreaming = true, SupportedInputModes = ["text/plain"] });
        var result = await A2AJsonRpcProcessor.ProcessRequestAsync(server, context.Request, context.RequestAborted).ConfigureAwait(false);
        return new DisposingResult(result, server);
    }

    /// <summary>The isolation key of one caller, workspace and agent.</summary>
    private sealed class FixedIsolationKey(string key) : AgentIsolationKeyProvider
    {
        public override ValueTask<string?> GetIsolationKeyAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(key);
    }

    /// <summary>Writes an answer, a stream included, then lets the server go.</summary>
    private sealed class DisposingResult(IResult inner, IAsyncDisposable owner) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            try
            {
                await inner.ExecuteAsync(httpContext).ConfigureAwait(false);
            }
            finally
            {
                await owner.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
