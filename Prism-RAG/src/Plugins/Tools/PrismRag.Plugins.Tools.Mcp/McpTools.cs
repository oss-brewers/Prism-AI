using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.AI.Agents;
using PrismRag.Infrastructure.Http;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Mcp;

[assembly: PrismRagPlugin(typeof(McpToolsPlugin))]

namespace PrismRag.Plugins.Tools.Mcp;

/// <summary>The tools of MCP servers (FR-TOOL-010, FR-TOOL-011): agents call the tools of the servers their workspace registered.</summary>
public sealed class McpToolsPlugin() : PrismRagPluginBase(PluginId, "MCP server tools", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.mcp";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<IMcpClientConnector, McpClientConnector>();
        builder.Services.TryAddSingleton<McpConnectionPool>();
        builder.Services.TryAddSingleton<IMcpToolSource, McpToolSource>();
    }
}

/// <summary>Opens a client session with an MCP server.</summary>
public interface IMcpClientConnector
{
    /// <summary>A connected client of the server.</summary>
    Task<McpClient> ConnectAsync(McpServerSettings server, CancellationToken cancellationToken);
}

/// <summary>
/// Connects with the official client: over HTTP through the guarded client, which refuses private addresses at
/// connection time unless the operator allowed the host; over stdio only when the operator allows it and the command is
/// on the allow-list (<see cref="McpUrlPolicy"/>).
/// </summary>
/// <param name="http">The guarded clients.</param>
/// <param name="options">The operator's settings.</param>
/// <param name="logs">Where the client logs.</param>
public sealed class McpClientConnector(IGuardedHttpClientFactory http, IOptions<McpOptions> options, ILoggerFactory? logs = null) : IMcpClientConnector
{
    /// <inheritdoc />
    public async Task<McpClient> ConnectAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        IClientTransport transport;
        if (server.Transport == McpTransports.Stdio)
        {
            if (McpUrlPolicy.StdioProblem(server.Command, options.Value) is { } problem)
            {
                throw new PermanentPortException(problem);
            }

            transport = new StdioClientTransport(new StdioClientTransportOptions { Name = server.Name, Command = server.Command!, Arguments = [.. server.Arguments] }, logs);
        }
        else
        {
            var url = server.Url ?? throw new PermanentPortException($"The MCP server '{server.Name}' has no address.");
            transport = new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Name = server.Name,
                    Endpoint = url,
                    TransportMode = server.Transport == McpTransports.Sse ? HttpTransportMode.Sse : HttpTransportMode.AutoDetect,
                    AdditionalHeaders = server.Headers.ToDictionary(header => header.Key, header => header.Value, StringComparer.OrdinalIgnoreCase),
                    EnableStandaloneGetStream = true,
                },
                http.CreateClient("mcp"),
                logs ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
                ownsHttpClient: true);
        }

        return await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = "Prism-RAG", Version = "1.0" } }, logs, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The clients of MCP servers, one per workspace, server and version of its settings (FR-TOOL-010): a client is reused
/// while it is used, closed after <see cref="McpOptions.IdleTimeout"/> unused, and made again, with a short backoff,
/// after its connection dropped; its tool list is kept until the server says it changed.
/// </summary>
/// <param name="connector">Opens the sessions.</param>
/// <param name="timeProvider">The clock of the idle expiry and the backoff.</param>
/// <param name="options">The operator's settings.</param>
public sealed class McpConnectionPool(IMcpClientConnector connector, TimeProvider timeProvider, IOptions<McpOptions> options) : IAsyncDisposable
{
    /// <summary>The waits before each attempt to connect.</summary>
    public static IReadOnlyList<TimeSpan> Backoff { get; } = [TimeSpan.Zero, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1)];

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How many connections are open.</summary>
    public int Count => _entries.Count;

    /// <summary>How many sessions were opened so far.</summary>
    public int Connections { get; private set; }

    /// <summary>The server's tools, from the open connection's list when it has one.</summary>
    public async Task<IReadOnlyList<McpClientTool>> ToolsAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        for (var attempt = 0; ; attempt++)
        {
            var entry = await EntryAsync(server, cancellationToken).ConfigureAwait(false);
            try
            {
                var now = timeProvider.GetUtcNow();
                if (entry.Tools is { } listed && now - entry.ListedAt <= options.Value.ToolListRefresh)
                {
                    return listed;
                }

                entry.Tools = [.. await entry.Client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)];
                entry.ListedAt = now;
                return entry.Tools;
            }
            catch (Exception failure) when (attempt == 0 && IsDropped(failure) && !cancellationToken.IsCancellationRequested)
            {
                await CloseAsync(Key(server)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Closes the connection of a server, as when it dropped; a caller that gave up closes nothing.</summary>
    public async Task CloseAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        cancellationToken.ThrowIfCancellationRequested();
        await CloseAsync(Key(server)).ConfigureAwait(false);
    }

    /// <summary>Closes the connections not used for longer than the idle timeout.</summary>
    public async Task CloseIdleAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow();
        foreach (var (key, entry) in _entries.Where(pair => now - pair.Value.LastUsed > options.Value.IdleTimeout).ToList())
        {
            await CloseAsync(key, entry).ConfigureAwait(false);
        }
    }

    /// <summary>Whether a failure means the connection is gone, so that a new one is worth making.</summary>
    public static bool IsDropped(Exception failure) =>
        failure is ClientTransportClosedException or IOException or HttpRequestException or ObjectDisposedException or InvalidOperationException;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var key in _entries.Keys.ToList())
        {
            await CloseAsync(key).ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    private static string Key(McpServerSettings server) => $"{server.Workspace}/{server.Id:N}/{server.Version}";

    private async Task<Entry> EntryAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        await CloseIdleAsync(cancellationToken).ConfigureAwait(false);
        var key = Key(server);
        if (_entries.TryGetValue(key, out var open))
        {
            open.LastUsed = timeProvider.GetUtcNow();
            return open;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_entries.TryGetValue(key, out open))
            {
                return open;
            }

            var client = await ConnectAsync(server, cancellationToken).ConfigureAwait(false);
            var entry = new Entry(client) { LastUsed = timeProvider.GetUtcNow() };
            entry.Notifications = client.RegisterNotificationHandler(NotificationMethods.ToolListChangedNotification, (_, _) =>
            {
                entry.Tools = null;
                return default;
            });
            _entries[key] = entry;
            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<McpClient> ConnectAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (Backoff[attempt] > TimeSpan.Zero)
            {
                await Task.Delay(Backoff[attempt], timeProvider, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var client = await connector.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
                Connections++;
                return client;
            }
            catch (Exception failure) when (attempt < Backoff.Count - 1 && IsDropped(failure) && !cancellationToken.IsCancellationRequested)
            {
                // The server may be restarting: try again after the next wait.
            }
            catch (Exception failure) when (failure is not (OperationCanceledException or PortException))
            {
                throw new TransientPortException($"The MCP server '{server.Name}' could not be reached: {failure.Message}", failure);
            }
        }
    }

    private Task CloseAsync(string key) => _entries.TryGetValue(key, out var entry) ? CloseAsync(key, entry) : Task.CompletedTask;

    private async Task CloseAsync(string key, Entry entry)
    {
        if (_entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
        {
            if (entry.Notifications is { } notifications)
            {
                await notifications.DisposeAsync().ConfigureAwait(false);
            }

            await entry.Client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class Entry(McpClient client)
    {
        public McpClient Client { get; } = client;

        public IReadOnlyList<McpClientTool>? Tools { get; set; }

        public DateTimeOffset ListedAt { get; set; }

        public DateTimeOffset LastUsed { get; set; }

        public IAsyncDisposable? Notifications { get; set; }
    }
}

/// <summary>
/// The tools of an MCP server as the model calls them (FR-TOOL-010, FR-TOOL-011): those named, or all, of those its
/// settings enable; each limited to its timeout, wrapped for approval when its settings ask, and with a failure of the
/// server answered as a message rather than thrown.
/// </summary>
/// <param name="pool">The connections.</param>
/// <param name="options">The operator's settings.</param>
/// <param name="timeProvider">The clock of the timeouts.</param>
public sealed class McpToolSource(McpConnectionPool pool, IOptions<McpOptions> options, TimeProvider timeProvider) : IMcpToolSource
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AITool>> CreateAsync(McpServerSettings server, IReadOnlyCollection<string>? tools, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        var listed = await pool.ToolsAsync(server, cancellationToken).ConfigureAwait(false);
        var made = new List<AITool>();
        foreach (var tool in listed.Where(tool => tools is null || tools.Count == 0 || tools.Contains(tool.Name)))
        {
            var settings = server.Tools.GetValueOrDefault(tool.Name) ?? new McpToolSettings();
            if (!settings.Enabled)
            {
                continue;
            }

            var timeout = settings.TimeoutMs is { } milliseconds ? TimeSpan.FromMilliseconds(milliseconds) : options.Value.ToolTimeout;
            AIFunction function = (AIFunction)ToolTimeouts.Apply([new Guarded(tool, server, pool)], timeout, timeProvider)[0];
            made.Add(settings.RequireApproval ? new ApprovalRequiredAIFunction(function) : function);
        }

        return made;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ToolDescriptor>> ListAsync(McpServerSettings server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        var listed = await pool.ToolsAsync(server, cancellationToken).ConfigureAwait(false);
        return [.. listed.Select(tool => new ToolDescriptor
        {
            Name = tool.Name,
            Description = string.IsNullOrWhiteSpace(tool.Description) ? tool.Name : tool.Description,
            ParameterSchema = JsonSchemaDocument.Parse(tool.JsonSchema.GetRawText()),
            RequiresApprovalByDefault = server.Tools.GetValueOrDefault(tool.Name)?.RequireApproval ?? false,
        })];
    }

    // A failure the server reports, or of its connection, is told to the model as a message. A call on a connection that
    // dropped is made once more on a new one: the pool closes the old one and lists the tools again.
    private sealed class Guarded(AIFunction inner, McpServerSettings server, McpConnectionPool pool) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try
            {
                try
                {
                    return await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not McpException && Dropped(failure, cancellationToken))
                {
                    await pool.CloseAsync(server, cancellationToken).ConfigureAwait(false);
                    var again = (await pool.ToolsAsync(server, cancellationToken).ConfigureAwait(false)).FirstOrDefault(tool => tool.Name == Name);
                    return again is null
                        ? $"The MCP server '{server.Name}' no longer has the tool {Name}."
                        : await again.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (McpException failure)
            {
                return $"The tool {Name} of the MCP server '{server.Name}' failed: {failure.Message}";
            }
            catch (Exception failure) when (failure is PortException || Dropped(failure, cancellationToken))
            {
                return $"The MCP server '{server.Name}' could not be reached: {failure.Message}";
            }
        }

        // A cancellation the caller did not ask for is the client's connection closing under it.
        private static bool Dropped(Exception failure, CancellationToken cancellationToken) =>
            !cancellationToken.IsCancellationRequested && (McpConnectionPool.IsDropped(failure) || failure is OperationCanceledException);
    }
}

/// <summary>
/// The tools of one MCP server as a tool provider (<c>TCK-TOOL</c>): its descriptors are those the server listed when the
/// provider was made.
/// </summary>
public sealed class McpToolProvider : IAgentToolProvider
{
    private readonly McpServerSettings _server;
    private readonly IMcpToolSource _source;
    private readonly IReadOnlyList<ToolDescriptor> _descriptors;

    private McpToolProvider(McpServerSettings server, IMcpToolSource source, IReadOnlyList<ToolDescriptor> descriptors)
    {
        _server = server;
        _source = source;
        _descriptors = descriptors;
    }

    /// <summary>A provider of a server's tools, listed now.</summary>
    public static async Task<McpToolProvider> CreateAsync(McpServerSettings server, IMcpToolSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new McpToolProvider(server, source, await source.ListAsync(server, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => _descriptors;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken) => _source.CreateAsync(_server, null, cancellationToken);
}
