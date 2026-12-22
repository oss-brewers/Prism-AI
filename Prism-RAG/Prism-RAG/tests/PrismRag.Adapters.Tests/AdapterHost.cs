using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters.Tests;

/// <summary>
/// An API on a test server with the adapters loaded through the plugin host, as the API host loads a dynamic plugin:
/// the endpoint modules they register are mapped, the permission filter checks every route against a permission service
/// that allows what the test says, and the caller is a key holder of the workspace.
/// </summary>
internal sealed class AdapterHost : IAsyncDisposable
{
    public static readonly WorkspaceId Workspace = new(Guid.Parse("019a0000-0000-7000-8000-000000000001"));

    public static readonly UserId Caller = new(Guid.Parse("019a0000-0000-7000-8000-000000000002"));

    private readonly WebApplication _app;

    private AdapterHost(WebApplication app, FakeCompletions completions, PluginRegistry registry)
    {
        _app = app;
        Completions = completions;
        Registry = registry;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public FakeCompletions Completions { get; }

    public PluginRegistry Registry { get; }

    /// <summary>What the permission service answers to a check with the adapters' scope; anything else is forbidden.</summary>
    public PermissionDecision Decision
    {
        get => _app.Services.GetRequiredService<PermissionScript>().Decision;
        set => _app.Services.GetRequiredService<PermissionScript>().Decision = value;
    }

    public static async Task<AdapterHost> StartAsync(IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        // Only the test's settings: the API host's own files, which a referenced project copies beside the tests, are not read.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        var completions = new FakeCompletions();
        builder.Services.AddRouting();
        builder.Services.AddAuthentication(KeyHolder.Name).AddScheme<AuthenticationSchemeOptions, KeyHolder>(KeyHolder.Name, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddPrismRagEndpointSecurity();
        builder.Services.AddSingleton<IResourceRefResolver, AgentResolver>();
        builder.Services.AddSingleton<PermissionScript>();
        builder.Services.AddSingleton<IPermissionService, ScriptedPermissions>();
        builder.Services.AddSingleton<IWorkspaceContext, FixedWorkspace>();
        builder.Services.AddSingleton<IAgentCompletions>(completions);
        var catalog = PluginCatalog.FromAssemblies(typeof(A2A.A2AAdapterPlugin).Assembly, typeof(AgUi.AgUiAdapterPlugin).Assembly, typeof(Declarative.DeclarativeAdapterPlugin).Assembly);
        var registry = PluginHost.Load(builder.Services, builder.Configuration, builder.Environment, catalog, PluginLoadOptions.FromConfiguration(builder.Configuration));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPrismRagEndpoints();
        await app.StartAsync(cancellationToken);
        return new AdapterHost(app, completions, registry);
    }

    public static Dictionary<string, string?> Enabled(params string[] plugins)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < plugins.Length; index++)
        {
            settings[$"PrismRag:Plugins:Load:Enabled:{index}"] = plugins[index];
        }

        return settings;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>Authenticates every request as an API key of <see cref="Caller"/> in <see cref="Workspace"/>.</summary>
    private sealed class KeyHolder(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Key";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [
                    new Claim(PrismRagClaimTypes.UserId, Caller.ToString()),
                    new Claim(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
                    new Claim(PrismRagClaimTypes.Workspace, Workspace.ToString()),
                ],
                Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
        }
    }

    private sealed class AgentResolver : IResourceRefResolver
    {
        public string Kind => AgentsResources.Agent;

        public ValueTask<ResourceRef?> ResolveAsync(HttpContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ResourceRef?>(AgentId.TryParse(context.Request.RouteValues["agentId"]?.ToString(), out var agent)
                ? new ResourceRef(Workspace, AgentsResources.Agent, agent.ToString())
                : null);
    }

    private sealed class PermissionScript
    {
        public PermissionDecision Decision { get; set; } = PermissionDecision.Allow;
    }

    private sealed class ScriptedPermissions(PermissionScript script) : IPermissionService
    {
        public ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(scope == AdapterRoutes.Scope ? script.Decision : PermissionDecision.DenyForbidden);

        public ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => ValueTask.FromResult(script.Decision == PermissionDecision.Allow);

        public ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => ValueTask.FromResult(Result.Success());

        public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
            where T : class, IShareable => source;

        public ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, System.Linq.Expressions.Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
            where T : class, IShareable => ValueTask.FromResult(source);
    }

    private sealed class FixedWorkspace : IWorkspaceContext
    {
        public WorkspaceId? Current => Workspace;

        public UserId? User => Caller;

        public WorkspaceRole? Role => WorkspaceRole.Owner;

        public bool IsSystem => false;
    }
}

/// <summary>
/// The Agents module's completions, scripted: one published agent, whose runs answer with the events the test gives.
/// It records each run's query and session, and which runs were recorded.
/// </summary>
internal sealed class FakeCompletions : IAgentCompletions
{
    public static readonly AgentId Agent = new(Guid.Parse("019a0000-0000-7000-8000-0000000000aa"));

    public static readonly AgentId Unpublished = new(Guid.Parse("019a0000-0000-7000-8000-0000000000bb"));

    private static readonly DateTimeOffset _at = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    public List<(string Query, Guid? Session)> Started { get; } = [];

    public List<RunId> Recorded { get; } = [];

    /// <summary>The events of the next runs; the answer <c>Hello from the agent.</c> in two pieces by default.</summary>
    public Func<RunId, IReadOnlyList<RunEventDto>> Script { get; set; } = run => Answer(run, "Hello ", "from the agent.");

    /// <summary>The error a run's start fails with, if any.</summary>
    public Error? StartFailure { get; set; }

    /// <summary>The published agent's description; none when null.</summary>
    public string? Description { get; set; } = "Answers questions about the helpdesk.";

    public Task<IReadOnlyList<RunnableAgentDto>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RunnableAgentDto>>([new RunnableAgentDto(Agent, "Helpdesk", _at) { Description = Description }]);

    public Task<Result<AgentCompletionRun>> StartAsync(AgentId agent, string query, Guid? session, CancellationToken cancellationToken)
    {
        if (StartFailure is { } failure)
        {
            return Task.FromResult<Result<AgentCompletionRun>>(failure);
        }

        Started.Add((query, session));
        var run = RunId.New();
        var next = session ?? IdFactory.System.NewGuid();
        return Task.FromResult<Result<AgentCompletionRun>>(new AgentCompletionRun(run, next, Stream(Script(run), cancellationToken)));
    }

    public Task RecordAsync(RunId run, CancellationToken cancellationToken)
    {
        Recorded.Add(run);
        return Task.CompletedTask;
    }

    public static IReadOnlyList<RunEventDto> Answer(RunId run, params string[] pieces) =>
        [
            Event(run, 1, RunEventTypes.RunStarted, new { }),
            .. pieces.Select((piece, index) => Event(run, index + 2, RunEventTypes.ContentDelta, new { nodeId = "agent", text = piece })),
            Event(run, pieces.Length + 2, RunEventTypes.RunCompleted, new { }),
        ];

    public static RunEventDto Event(RunId run, long sequence, string type, object data) =>
        new(run, sequence, _at, type, "agent", JsonSerializer.SerializeToElement(data));

    private static async IAsyncEnumerable<RunEventDto> Stream(IReadOnlyList<RunEventDto> events, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var runEvent in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return runEvent;
        }
    }
}
