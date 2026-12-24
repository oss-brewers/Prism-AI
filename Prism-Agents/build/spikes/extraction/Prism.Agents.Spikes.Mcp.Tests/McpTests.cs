using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using Prism.Agents;
using Prism.Agents.Spikes.Mcp;
using Prism.Agents.Spikes.Net;
using Prism.Agents.Spikes.Tools;
using Prism.Agents.Tenancy;
using ToolDescriptor = Prism.Agents.Tools.ToolDescriptor;
using ToolRisk = Prism.Agents.Tools.ToolRisk;
using Microsoft.Extensions.DependencyInjection;

// Lifted from Prism-RAG tests/PrismRag.Plugins.Tools.Tests/McpTests.cs, whole. What changed is marked "Spike:".
namespace Prism.Agents.Spikes.Mcp.Tests;

/// <summary>An MCP test server, and the plugin's parts pointed at it.</summary>
public sealed class McpRig : IAsyncLifetime
{
    private ServiceProvider? _services;

    public McpTestServer Server { get; private set; } = null!;

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public IOptions<McpOptions> Options { get; } = Microsoft.Extensions.Options.Options.Create(new McpOptions { ToolTimeout = TimeSpan.FromSeconds(10) });

    public CountingConnector Connector { get; private set; } = null!;

    public McpServerSettings Settings(params (string Tool, McpToolSettings Settings)[] tools) =>
        new(Guid.Parse("00000000-0000-0000-0000-000000000001"), TenantId.Parse("tenant-1") /* Spike: was WorkspaceId.Parse("ws_00000000000000000000000000000001") */, "test", McpTransports.Http)
        {
            Url = Server.Endpoint,
            Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer mcp-secret-token" },
            Tools = tools.ToDictionary(tool => tool.Tool, tool => tool.Settings, StringComparer.Ordinal),
            Version = "1",
        };

    public McpConnectionPool Pool() => new(Connector, Clock, Options);

    /// <summary>A pool on the real clock, for a test that waits out the reconnect backoff.</summary>
    public McpConnectionPool RealTimePool() => new(Connector, TimeProvider.System, Options);

    public async ValueTask InitializeAsync()
    {
        Server = await McpTestServer.StartAsync(TestContext.Current.CancellationToken);
        _services = ToolHosts.Services(allowPrivate: true);
        Connector = new CountingConnector(new McpClientConnector(_services.GetRequiredService<IGuardedHttpClientFactory>(), Options));
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }
    }
}

/// <summary>Counts the sessions, and keeps the last client so that a test can drop it.</summary>
public sealed class CountingConnector(IMcpClientConnector inner) : IMcpClientConnector
{
    public int Count { get; private set; }

    public McpClient? Last { get; private set; }

    public async Task<McpClient> ConnectAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        Count++;
        return Last = await inner.ConnectAsync(server, cancellationToken);
    }
}

/// <summary>The tools of an MCP server through the plugin (FR-TOOL-010, FR-TOOL-011).</summary>
[Trait("Category", "Component")]
public sealed class McpToolProviderTests(McpRig rig) : IClassFixture<McpRig>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_servers_tools__appear_with_their_schemas__and_a_call_returns_the_result_with_the_header_sent()
    {
        await using var pool = rig.Pool();
        var source = new McpToolSource(pool, rig.Options, TimeProvider.System);

        var listed = await source.ListAsync(rig.Settings(), Cancellation);
        var tools = await source.CreateAsync(rig.Settings(), ["add", "header"], Cancellation);
        var sum = await ((AIFunction)tools.Single(tool => tool.Name == "add")).InvokeAsync(new AIFunctionArguments { ["a"] = 2, ["b"] = 3 }, Cancellation);
        var header = await ((AIFunction)tools.Single(tool => tool.Name == "header")).InvokeAsync(new AIFunctionArguments(), Cancellation);

        listed.Select(tool => tool.Name).Should().Contain(["echo", "add", "slow", "fail", "header"]);
        // Spike: ".Root" dropped: the descriptor's schema is a JsonElement.
        listed.Single(tool => tool.Name == "add").ParameterSchema.GetProperty("properties").TryGetProperty("a", out _).Should().BeTrue();
        tools.Should().HaveCount(2);
        JsonSerializer.Serialize(sum).Should().Contain("5");
        JsonSerializer.Serialize(header).Should().Contain("Bearer mcp-secret-token");
    }

    [Fact]
    public async Task A_tools_timeout_is_enforced__its_approval_wraps_it__a_disabled_tool_is_left_out__and_a_server_error_is_a_message()
    {
        await using var pool = rig.Pool();
        var source = new McpToolSource(pool, rig.Options, TimeProvider.System);
        var settings = rig.Settings(("slow", new McpToolSettings(TimeoutMs: 200)), ("echo", new McpToolSettings(RequireApproval: true)), ("add", new McpToolSettings(Enabled: false)));

        var tools = await source.CreateAsync(settings, null, Cancellation);
        var slow = await ((AIFunction)tools.Single(tool => tool.Name == "slow")).InvokeAsync(new AIFunctionArguments { ["milliseconds"] = 5000 }, Cancellation);
        var failed = await ((AIFunction)tools.Single(tool => tool.Name == "fail")).InvokeAsync(new AIFunctionArguments(), Cancellation);

        slow!.ToString().Should().Contain("did not answer within 0.2 seconds");
        tools.Single(tool => tool.Name == "echo").Should().BeOfType<ApprovalRequiredAIFunction>();
        tools.Should().NotContain(tool => tool.Name == "add");
        JsonSerializer.Serialize(failed).Should().Contain("The tool broke.");
        // Spike: "(await source.ListAsync(settings, Cancellation)).Single(tool => tool.Name == \"echo\").RequiresApprovalByDefault.Should().BeTrue();"
        // removed: WP-1.1's ToolDescriptor has no such member (approval is a verdict of screening). The descriptor carries the server's risk instead.
        (await source.ListAsync(settings, Cancellation)).Single(tool => tool.Name == "echo").Risk.Should().Be(ToolRisk.Destructive);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached__a_private_one__and_stdio_without_leave__are_refused()
    {
        await using var pool = rig.RealTimePool();
        var unreachable = rig.Settings() with { Url = new Uri("http://127.0.0.1:1/mcp"), Version = "unreachable" };
        var stdio = rig.Settings() with { Transport = McpTransports.Stdio, Command = "node", Version = "stdio" };
        var addressless = rig.Settings() with { Url = null, Version = "none" };

        await FluentActions.Awaiting(() => pool.ToolsAsync(unreachable, Cancellation)).Should().ThrowAsync<TransientPortException>();
        await FluentActions.Awaiting(() => pool.ToolsAsync(stdio, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => pool.ToolsAsync(addressless, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        McpUrlPolicy.StdioProblem("node", new McpOptions { AllowStdio = true }).Should().Contain("not one the operator lists");
        var allowed = new McpOptions { AllowStdio = true };
        allowed.StdioCommands.Add("node");
        McpUrlPolicy.StdioProblem("node", allowed).Should().BeNull();
        (await McpUrlPolicy.UrlProblemAsync(new Uri("http://10.0.0.5/mcp"), new OutboundHttpOptions(), Cancellation)).Should().Contain("private address");
        (await McpUrlPolicy.UrlProblemAsync(new Uri("ftp://example.org/"), new OutboundHttpOptions(), Cancellation)).Should().Contain("http or https");
        var outbound = new OutboundHttpOptions();
        outbound.AllowedHosts.Add("10.0.0.5");
        (await McpUrlPolicy.UrlProblemAsync(new Uri("http://10.0.0.5/mcp"), outbound, Cancellation)).Should().BeNull();
        (await McpUrlPolicy.UrlProblemAsync(new Uri("http://no-such-host.invalid/"), new OutboundHttpOptions(), Cancellation)).Should().Contain("cannot be resolved");
    }
}

/// <summary>The pool of connections (FR-TOOL-010), with a fake clock.</summary>
[Trait("Category", "Component")]
public sealed class McpConnectionPoolTests(McpRig rig) : IClassFixture<McpRig>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_is_reused__and_one_idle_past_the_timeout_is_closed()
    {
        await using var pool = rig.Pool();
        var before = rig.Connector.Count;

        await pool.ToolsAsync(rig.Settings(), Cancellation);
        await pool.ToolsAsync(rig.Settings(), Cancellation);
        rig.Clock.Advance(rig.Options.Value.IdleTimeout + TimeSpan.FromSeconds(1));
        await pool.CloseIdleAsync(Cancellation);
        var afterIdle = pool.Count;
        await pool.ToolsAsync(rig.Settings(), Cancellation);

        (rig.Connector.Count - before).Should().Be(2, "the second call reused the connection, and the one after the idle timeout made a new one");
        afterIdle.Should().Be(0);
        pool.Connections.Should().Be(2);
    }

    [Fact]
    public async Task A_dropped_connection__is_made_again()
    {
        await using var pool = rig.Pool();
        var settings = rig.Settings() with { Version = "drop" };
        await pool.ToolsAsync(settings, Cancellation);
        await pool.CloseAsync(settings, Cancellation);
        await pool.ToolsAsync(settings, Cancellation);
        var dropped = rig.Connector.Last!;
        await dropped.DisposeAsync();

        var tools = await new McpToolSource(pool, rig.Options, TimeProvider.System).CreateAsync(settings, ["echo"], Cancellation);
        var echoed = await ((AIFunction)tools.Single()).InvokeAsync(new AIFunctionArguments { ["text"] = "back" }, Cancellation);

        JsonSerializer.Serialize(echoed).Should().Contain("back");
        rig.Connector.Last.Should().NotBeSameAs(dropped);
    }

    [Fact]
    public async Task The_tool_list__is_listed_again_when_the_server_says_it_changed()
    {
        await using var pool = rig.Pool();
        var settings = rig.Settings() with { Version = "changes" };
        (await pool.ToolsAsync(settings, Cancellation)).Select(tool => tool.Name).Should().NotContain("added");

        rig.Server.AddTool("added", "yes");

        var waited = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyList<McpClientTool> tools;
        do
        {
            await Task.Delay(50, Cancellation);
            tools = await pool.ToolsAsync(settings, Cancellation);
        }
        while (tools.All(tool => tool.Name != "added") && waited.Elapsed < TimeSpan.FromSeconds(15));

        tools.Select(tool => tool.Name).Should().Contain("added");
    }
}

/// <summary><c>TCK-TOOL</c> for the tools of an MCP server.</summary>
public sealed class McpToolFixture : AgentToolFixture
{
    private readonly McpRig _rig = new();
    private McpConnectionPool? _pool;
    private IToolProvider? _provider; // Spike: was IAgentToolProvider

    public override IToolProvider Provider => _provider ?? throw new InvalidOperationException("Not started.");

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new("echo", new Dictionary<string, object?> { ["text"] = "hello" }), new("add", new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("fail", new Dictionary<string, object?>())];

    public override IReadOnlyDictionary<string, string> Credentials { get; } = new Dictionary<string, string> { ["header"] = "Bearer mcp-secret-token" };

    public override async ValueTask InitializeAsync()
    {
        await _rig.InitializeAsync();
        _pool = _rig.Pool();
        var settings = _rig.Settings(("slow", new McpToolSettings(Enabled: false)), ("header", new McpToolSettings(Enabled: false)));
        _provider = await McpToolProvider.CreateAsync(settings, new FilteredSource(new McpToolSource(_pool, _rig.Options, TimeProvider.System)), TestContext.Current.CancellationToken);
        await base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_pool is not null)
        {
            await _pool.DisposeAsync();
        }

        await _rig.DisposeAsync();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    // The descriptors of the enabled tools only, as an agent sees them.
    private sealed class FilteredSource(IMcpToolSource inner) : IMcpToolSource
    {
        public ValueTask<IReadOnlyList<AITool>> CreateAsync(McpServerSettings server, IReadOnlyCollection<string>? tools, CancellationToken cancellationToken) => inner.CreateAsync(server, tools, cancellationToken);

        public async Task<IReadOnlyList<ToolDescriptor>> ListAsync(McpServerSettings server, CancellationToken cancellationToken) =>
            [.. (await inner.ListAsync(server, cancellationToken)).Where(tool => server.Tools.GetValueOrDefault(tool.Name)?.Enabled != false)];
    }
}

[Trait("Category", "Conformance")]
public sealed class McpToolConformance(McpToolFixture fixture) : AgentToolConformanceTests<McpToolFixture>(fixture), IClassFixture<McpToolFixture>;
