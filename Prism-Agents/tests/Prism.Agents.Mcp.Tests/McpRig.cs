using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Server;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Hosting;
using Prism.Gateway.Testing;

namespace Prism.Agents.Mcp.Tests;

/// <summary>An MCP test server and the MCP client's services pointed at it: Prism-Agents with its outbound guard (loopback allowed by name, as
/// an operator allows a host), the MCP client, a secret provider of the test's, a fake clock and a log that keeps every line.</summary>
public sealed class McpRig : IAsyncDisposable
{
    public static readonly TenantId TenantA = new("tenant-a");
    public static readonly TenantId TenantB = new("tenant-b");

    private McpRig(McpTestServer server, ServiceProvider services, FakeTimeProvider clock, TestSecrets secrets, CapturingLog log)
    {
        Server = server;
        Services = services;
        Clock = clock;
        Secrets = secrets;
        Log = log;
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public McpTestServer Server { get; }

    public ServiceProvider Services { get; }

    public FakeTimeProvider Clock { get; }

    public TestSecrets Secrets { get; }

    public CapturingLog Log { get; }

    public McpConnectionPool Pool => Services.GetRequiredService<McpConnectionPool>();

    public static async Task<McpRig> StartAsync(IEnumerable<McpServerTool>? extra = null, Action<McpOptions>? mcp = null, Action<PrismAgentsOptions>? agents = null, bool markGuard = false)
    {
        var server = await McpTestServer.StartAsync(extra, Ct);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var secrets = new TestSecrets();
        secrets.Set(TenantId.Default.Value, "mcp-token", "Bearer default-token-7c1f");
        secrets.Set(TenantA.Value, "mcp-token", "Bearer tenant-a-token-3e9d");
        secrets.Set(TenantB.Value, "mcp-token", "Bearer tenant-b-token-a42b");
        secrets.Set(null, "mcp-token", "Bearer deployment-token-55c0");
        var log = new CapturingLog();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<ISecretProvider>(secrets);
        services.AddLogging(l => l.AddProvider(log).SetMinimumLevel(LogLevel.Trace));
        services.AddPrismAgents(o =>
        {
            o.Http.Outbound.RequireTls = false;
            o.Http.Outbound.AllowedHosts.Add("127.0.0.1");
            agents?.Invoke(o);
        }).AddMcpTools(configure: mcp);
        if (markGuard)
        {
            MarkingGuardFactory.Decorate(services);
        }
        return new McpRig(server, services.BuildServiceProvider(), clock, secrets, log);
    }

    /// <summary>The registration of the test server, named <c>test</c>, whose requests carry the <c>Authorization</c> header from the secret
    /// <c>mcp-token</c>.</summary>
    public McpServerRegistration Registration(ToolRisk risk = ToolRisk.ReadOnly, params (string Tool, McpToolSettings Settings)[] tools) => new()
    {
        Name = "test",
        Transport = McpTransportKind.StreamableHttp,
        Url = Server.Endpoint,
        Headers = new Dictionary<string, string> { ["Authorization"] = "mcp-token" },
        DefaultRisk = risk,
        Tools = tools.ToDictionary(t => t.Tool, t => t.Settings, StringComparer.Ordinal),
    };

    public Task<McpToolProvider> ProviderAsync(McpServerRegistration? server = null, TenantId? tenant = null) =>
        McpToolProvider.CreateAsync(server ?? Registration(), Pool, tenant ?? TenantId.Default, Ct);

    /// <summary>A tool's function for a run of the tenant, as the pipeline resolves it.</summary>
    public async Task<AIFunction> FunctionAsync(McpToolProvider provider, string tool, TenantId? tenant = null) =>
        (await provider.CreateToolsAsync(new ToolActivationContext(tenant ?? TenantId.Default, RunId.New(Clock), "support", null, Services), Ct)).Single(f => f.Name == tool);

    /// <summary>Invokes a function with the context the pipeline would bind.</summary>
    public async Task<object?> InvokeAsync(AIFunction function, object? arguments = null, TenantId? tenant = null, string callId = "c1")
    {
        var context = new ToolContext
        {
            Tenant = tenant ?? TenantId.Default,
            Session = SessionId.New(Clock),
            Run = RunId.New(Clock),
            Agent = "support",
            Step = 0,
            CallId = callId,
            Logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger("tool"),
            Services = Services,
            Cancellation = Ct,
        };
        var values = arguments is null ? new Dictionary<string, object?>() :
            System.Text.Json.JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal);
        return await function.InvokeAsync(new AIFunctionArguments(values) { Services = Services, Context = new Dictionary<object, object?> { [typeof(ToolContext)] = context } }, Ct);
    }

    /// <summary>A host whose agent <c>support</c> has the provider's tools and answers from the scripted model <c>helper</c>.</summary>
    public static Task<AgentTestHost> HostAsync(McpToolProvider provider, params ScriptedResponse[] script) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("support", a => a.WithInstructions("You help with orders.").UseModel("scripted/helper").AddTools(provider))
            .BuildAsync(Ct);

    /// <summary>Runs the agent to its end, and returns its result and its first step.</summary>
    public static async Task<(RunResult Result, StepRecord Step)> RunAsync(AgentTestHost host, string text = "Please help.")
    {
        var result = await host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, text)] }, Ct);
        var step = (await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, result.Run, 0, Ct)).Step!;
        return (result, step);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Server.DisposeAsync();
    }
}

/// <summary>A secret provider of the test's: values by tenant and name, with a version that changes when a value is set again.</summary>
public sealed class TestSecrets : ISecretProvider
{
    private readonly ConcurrentDictionary<(string? Tenant, string Name), (string Value, int Version)> _values = new();

    public ConcurrentQueue<(string? Tenant, string Name)> Reads { get; } = new();

    public IEnumerable<string> Values => _values.Values.Select(v => v.Value);

    public void Set(string? tenant, string name, string value) =>
        _values.AddOrUpdate((tenant, name), (value, 1), (_, old) => (value, old.Version + 1));

    public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
    {
        Reads.Enqueue((tenant, reference.Name));
        return _values.TryGetValue((tenant, reference.Name), out var value)
            ? ValueTask.FromResult(new SecretValue(value.Value, value.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            : throw new KeyNotFoundException($"No secret '{reference.Name}' for the tenant '{tenant}'.");
    }
}

/// <summary>A log that keeps every line and exception, for the capture test.</summary>
public sealed class CapturingLog : ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Lines.Enqueue($"{category} {logLevel} {formatter(state, exception)} {exception}");
    }
}
