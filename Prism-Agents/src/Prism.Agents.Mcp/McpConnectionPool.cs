using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Mcp;

/// <summary>The connections to MCP servers (design 06, section 7; TEN-7, SEC-12): one client for a tenant, a server and a version of its
/// registration, never shared between tenants. A connection is reused while it is used; the reaper closes one that has been idle for
/// <see cref="McpOptions.IdleTimeout"/>, and no connection outlives <c>Prism:Agents:Secrets:MaxAge</c>, so that a rotated credential is used
/// without a restart: a connection that has reached the age is handed out no more and is closed when its last call ends. A tenant holds at most
/// <see cref="McpOptions.MaxConnectionsPerTenant"/>. A server's tool list is kept until the server announces a change or
/// <see cref="McpOptions.ToolListRefresh"/> passes. A connection the guard refuses is recorded as <c>outbound.blocked</c> in the tenant's chain.</summary>
public sealed class McpConnectionPool : IAsyncDisposable, IDisposable
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Entry, byte> _retiring = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _unreachable = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _plainText = new(StringComparer.Ordinal);
    private readonly IMcpClientConnector _connector;
    private readonly IServiceProvider _services;
    private readonly IOptions<McpOptions> _options;
    private readonly IOptions<PrismAgentsOptions> _agents;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private int _connections;
    private bool _disposed;

    internal McpConnectionPool(IMcpClientConnector connector, IServiceProvider services, IOptions<McpOptions> options, IOptions<PrismAgentsOptions> agents, TimeProvider time,
        ILogger<McpConnectionPool>? logger = null)
    {
        _connector = connector;
        _services = services;
        _options = options;
        _agents = agents;
        _time = time;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>The operator's settings of the client.</summary>
    internal IOptions<McpOptions> Options => _options;

    /// <summary>The servers whose last connection, for any tenant, could not be made, by name, with when it failed; a server leaves the list when a
    /// connection to it is made. Names only, the operator's: no address, no credential and no tenant (the health check reads it, WP-8.4).</summary>
    internal IReadOnlyDictionary<string, DateTimeOffset> UnreachableServers => _unreachable;

    /// <summary>The outbound guard's settings, which a server's address is checked against when it is registered.</summary>
    internal OutboundHttpOptions Outbound => _services.GetRequiredService<IGuardedHttpClientFactory>().Options;

    /// <summary>Names, once for each server and address, a registration whose own setting lets it use plain http (design 09, section 11;
    /// NFR-SEC-1; WP-9.4, R-16): when its provider is made, which is when the host composes its agents.</summary>
    internal void WarnOfPlainText(McpServerRegistration server)
    {
        if (server is { AllowPlainHttp: true, Transport: McpTransportKind.StreamableHttp, Url: { Scheme: "http" } url }
            && _plainText.TryAdd(server.Name + " " + url.GetLeftPart(UriPartial.Authority), 0))
        {
            _logger.LogWarning("The MCP server '{Server}' at {Address} uses plain text, without TLS, as its registration's AllowPlainHttp allows.", server.Name,
                url.GetLeftPart(UriPartial.Authority));
        }
    }

    /// <summary>How many connections are open.</summary>
    public int Count => _entries.Count;

    /// <summary>How many connections were made so far.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>How many connections a tenant holds.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The count.</returns>
    public int CountOf(TenantId tenant) => _entries.Values.Count(e => e.Tenant == tenant);

    /// <summary>The clients of a tenant's open connections, for the tests of isolation and rotation.</summary>
    internal IReadOnlyList<McpClient> ClientsOf(TenantId tenant) => [.. _entries.Values.Where(e => e.Tenant == tenant).Select(e => e.Client)];

    /// <summary>Closes every connection that has been idle longer than <see cref="McpOptions.IdleTimeout"/> or is older than
    /// <c>Prism:Agents:Secrets:MaxAge</c>; one that is older and still in use is closed when its last call ends. The reaper calls it.</summary>
    /// <param name="ct">Cancels the sweep.</param>
    /// <returns>How many connections were closed.</returns>
    public async ValueTask<int> CloseExpiredAsync(CancellationToken ct)
    {
        var closed = 0;
        foreach (var entry in _entries.Values.ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (Aged(entry))
            {
                entry.Retired = true;
            }

            if (entry.Users == 0 && (entry.Retired || _time.GetUtcNow() - entry.LastUsed >= _options.Value.IdleTimeout) && await CloseAsync(entry))
            {
                closed++;
            }
        }

        return closed;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var entry in _entries.Values.Concat(_retiring.Keys).ToList())
        {
            await CloseAsync(entry, force: true);
        }

        foreach (var gate in _gates.Values)
        {
            gate.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>A connection of the tenant to the server, held until the lease is disposed.</summary>
    internal async ValueTask<Lease> AcquireAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var key = Key(tenant, server);
        if (Take(key) is { } open)
        {
            return new Lease(this, open);
        }

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (Take(key) is { } raced)
            {
                return new Lease(this, raced);
            }

            // A connection under the key that has aged or dropped is replaced: closed now when idle, else when its last call ends.
            if (_entries.TryGetValue(key, out var stale) && _entries.TryRemove(new KeyValuePair<string, Entry>(key, stale)))
            {
                _retiring[stale] = 0;
                await CloseAsync(stale);
            }

            await MakeRoomAsync(tenant, server);
            var client = await ConnectAsync(tenant, server, ct);
            var entry = new Entry(key, tenant, server.Name, client, _time.GetUtcNow());
            entry.Notifications = client.RegisterNotificationHandler(NotificationMethods.ToolListChangedNotification, (_, _) =>
            {
                entry.Tools = null;
                return default;
            });
            entry.UsersField = 1;
            _entries[key] = entry;
            Interlocked.Increment(ref _connections);
            return new Lease(this, entry);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The server's tools as the tenant's connection lists them, from the list kept while it is fresh.</summary>
    internal async ValueTask<IReadOnlyList<Tool>> ToolsAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var lease = await AcquireAsync(tenant, server, ct);
            var entry = lease.Entry;
            try
            {
                var now = _time.GetUtcNow();
                if (entry.Tools is { } listed && now - entry.ListedAt < _options.Value.ToolListRefresh)
                {
                    return listed;
                }

                var tools = await entry.Client.ListToolsAsync(cancellationToken: ct);
                entry.ListedAt = now;
                entry.Tools = [.. tools.Select(t => t.ProtocolTool)];
                return entry.Tools;
            }
            catch (Exception failure) when (attempt == 0 && IsDropped(failure) && !ct.IsCancellationRequested)
            {
                // The connection went away under the list: make a new one and list once more.
                lease.Drop();
            }
            catch (Exception failure) when (failure is not (OperationCanceledException or ToolException or AgentException) && !ct.IsCancellationRequested)
            {
                lease.Drop();
                throw Unreachable(server, failure);
            }
        }
    }

    /// <summary>Whether a failure means the connection is gone, so that a new one is worth making.</summary>
    internal static bool IsDropped(Exception failure) =>
        failure is ClientTransportClosedException or IOException or HttpRequestException or ObjectDisposedException
        || (failure is InvalidOperationException && failure is not McpException);

    internal static ToolTransientException Unreachable(McpServerRegistration server, Exception failure) =>
        new($"The MCP server '{server.Name}' could not be reached; the call did not run.", AgentErrorCodes.ToolFailed, failure);

    private static string Key(TenantId tenant, McpServerRegistration server) => string.Create(CultureInfo.InvariantCulture, $"{tenant.Value}\u001f{server.Name}\u001f{server.Stamp}");

    private bool Aged(Entry entry) => _time.GetUtcNow() - entry.CreatedAt >= _agents.Value.Secrets.MaxAge;

    // An open connection that is neither retired nor aged, with one more user.
    private Entry? Take(string key)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            return null;
        }

        lock (entry)
        {
            if (entry.Retired || entry.Closed || Aged(entry))
            {
                entry.Retired = true;
                return null;
            }

            entry.UsersField++;
            entry.LastUsed = _time.GetUtcNow();
            return entry;
        }
    }

    // The tenant's cap: the tenant's idle connections are closed, least recently used first, to make room; when none is idle, the call is refused.
    private async ValueTask MakeRoomAsync(TenantId tenant, McpServerRegistration server)
    {
        var cap = _options.Value.MaxConnectionsPerTenant;
        foreach (var idle in _entries.Values.Where(e => e.Tenant == tenant && e.Users == 0).OrderBy(e => e.LastUsed).ToList())
        {
            if (CountOf(tenant) < cap)
            {
                break;
            }

            await CloseAsync(idle);
        }

        if (CountOf(tenant) >= cap)
        {
            throw new ToolTransientException(
                $"The tenant holds as many connections to MCP servers as it may ({cap}); the call of the MCP server '{server.Name}' did not run.", AgentErrorCodes.ToolFailed);
        }
    }

    private async Task<McpClient> ConnectAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        try
        {
            var client = await _connector.ConnectAsync(tenant, server, ct);
            _unreachable.TryRemove(server.Name, out _);
            return client;
        }
        catch (Exception failure) when (Blocked(failure) is { } blocked)
        {
            await RecordBlockedAsync(tenant, server, blocked);
            throw new ToolException($"The MCP server '{server.Name}' is at an address the outbound guard refuses ({blocked.Reason}); the call did not run.",
                AgentErrorCodes.OutboundBlocked, blocked);
        }
        catch (PermanentPortException refused)
        {
            // The operator's policy, such as stdio that is not allowed: the message is ours, and names no credential.
            throw new ToolException(refused.Message, AgentErrorCodes.ToolNotAvailable, refused);
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or ToolException or AgentException) || (failure is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogWarning(failure, "The MCP server {Server} could not be reached for the tenant {Tenant}.", server.Name, tenant);
            _unreachable[server.Name] = _time.GetUtcNow();
            throw Unreachable(server, failure);
        }
    }

    private static OutboundBlockedException? Blocked(Exception failure)
    {
        for (var inner = failure; inner is not null; inner = inner.InnerException)
        {
            if (inner is OutboundBlockedException blocked)
            {
                return blocked;
            }

            if (inner is AggregateException aggregate && aggregate.InnerExceptions.Select(Blocked).FirstOrDefault(b => b is not null) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // The guard knows no tenant: the record of its refusal is written here, in the tenant's chain (design 09, section 8.1). It holds the server's
    // name, the host and the reason, never a credential.
    internal async Task RecordBlockedAsync(TenantId tenant, McpServerRegistration server, OutboundBlockedException blocked)
    {
        if (_services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = "mcp:" + server.Name,
            Action = AuditActions.OutboundBlocked,
            TargetKind = "mcp_server",
            TargetId = server.Name,
            Outcome = AuditOutcomes.Denied,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["host"] = blocked.Host, ["reason"] = blocked.Reason.ToString(), ["purpose"] = "mcp:" + server.Name },
            At = _time.GetUtcNow(),
        }, CancellationToken.None);
    }

    private async ValueTask Release(Entry entry, bool drop)
    {
        int users;
        lock (entry)
        {
            users = --entry.UsersField;
            entry.LastUsed = _time.GetUtcNow();
            if (drop)
            {
                entry.Retired = true;
            }
        }

        if (users == 0 && (entry.Retired || Aged(entry)))
        {
            await CloseAsync(entry);
        }
    }

    private async ValueTask<bool> CloseAsync(Entry entry, bool force = false)
    {
        lock (entry)
        {
            if (entry.Closed || (entry.Users > 0 && !force))
            {
                return false;
            }

            entry.Closed = true;
        }

        _entries.TryRemove(new KeyValuePair<string, Entry>(entry.Key, entry));
        _retiring.TryRemove(entry, out _);
        try
        {
            if (entry.Notifications is { } notifications)
            {
                await notifications.DisposeAsync();
            }

            await entry.Client.DisposeAsync();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            _logger.LogDebug(failure, "The connection of the tenant {Tenant} to the MCP server {Server} did not close cleanly.", entry.Tenant, entry.Server);
        }

        return true;
    }

    /// <summary>A connection held by a caller.</summary>
    internal sealed class Lease(McpConnectionPool pool, Entry entry) : IAsyncDisposable
    {
        private bool _dropped;
        private int _released;

        public Entry Entry { get; } = entry;

        public McpClient Client => Entry.Client;

        /// <summary>Marks the connection as gone, so that it is closed when its last call ends and never handed out again.</summary>
        public void Drop() => _dropped = true;

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 0 ? pool.Release(Entry, _dropped) : ValueTask.CompletedTask;
    }

    /// <summary>An open connection.</summary>
    internal sealed class Entry(string key, TenantId tenant, string server, McpClient client, DateTimeOffset createdAt)
    {
        public int UsersField;

        public string Key { get; } = key;

        public TenantId Tenant { get; } = tenant;

        public string Server { get; } = server;

        public McpClient Client { get; } = client;

        public DateTimeOffset CreatedAt { get; } = createdAt;

        public DateTimeOffset LastUsed { get; set; } = createdAt;

        public int Users => Volatile.Read(ref UsersField);

        public bool Retired { get; set; }

        public bool Closed { get; set; }

        public IReadOnlyList<Tool>? Tools { get; set; }

        public DateTimeOffset ListedAt { get; set; }

        public IAsyncDisposable? Notifications { get; set; }
    }
}
