using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Mcp;

/// <summary>Opens a client session with an MCP server for a tenant.</summary>
internal interface IMcpClientConnector
{
    /// <summary>A connected client of the server, made for the tenant with the credentials of the moment.</summary>
    Task<McpClient> ConnectAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct);
}

/// <summary>Connects with the official client (design 06, section 7): over Streamable HTTP through a client of the outbound guard, which checks
/// the address at every connection (SEC-11), over plain http only where the registration allows it; over stdio only when the operator allows it
/// and lists the command, with an environment of its own. The header secrets are fetched
/// from the host's secret provider when the connection is made, in the tenant's scope or the deployment's as the registration says (SEC-4,
/// SEC-12), and revealed into that connection's headers alone. The client advertises no capability: a server that asks it for sampling, roots
/// or elicitation is refused.</summary>
internal sealed class McpClientConnector(IServiceProvider services, IOptions<McpOptions> options, IOptions<PrismAgentsOptions> agents, ILoggerFactory? logs = null)
    : IMcpClientConnector
{
    private static readonly string Version = typeof(McpClientConnector).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public async Task<McpClient> ConnectAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        ILoggerFactory factory = logs is null ? NullLoggerFactory.Instance : new McpLogs(logs);
        IClientTransport transport;
        if (server.Transport == McpTransportKind.Stdio)
        {
            transport = new StdioClientTransport(await StdioOptionsAsync(tenant, server, ct), factory);
        }
        else
        {
            var url = server.Url ?? throw new PermanentPortException($"The MCP server '{server.Name}' has no address.");
            var headers = await RevealAsync(tenant, server, server.Headers, "headers", ct);
            var guarded = services.GetRequiredService<IGuardedHttpClientFactory>();

            // Plain http is the registration's own opt-in, to its own host alone (NFR-SEC-1; WP-9.4, R-16).
            var client = server.AllowPlainHttp
                ? guarded.CreateClient(Purpose(server), new OutboundClientOptions { PlainHttpHosts = [url.IdnHost] })
                : guarded.CreateClient(Purpose(server));

            // The client's timeout bounds the whole of a request, the server's event stream included; a connection lives no longer than the
            // secrets' maximum age, after which the reaper closes it, so its stream is given that long. Each call is bounded by its own
            // cancellation, which the tool pipeline cancels at the tool's timeout.
            client.Timeout = agents.Value.Secrets.MaxAge + options.Value.ConnectTimeout;
            transport = new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Name = server.Name,
                    Endpoint = url,
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = headers,
                    EnableStandaloneGetStream = true,
                    ConnectionTimeout = options.Value.ConnectTimeout,
                },
                client,
                factory,
                ownsHttpClient: true);
        }

        var clientOptions = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "Prism-Agents", Version = Version },
            InitializationTimeout = options.Value.ConnectTimeout,
        };
        return await McpClient.CreateAsync(transport, clientOptions, factory, ct);
    }

    /// <summary>The purpose of a server's guarded clients, <c>mcp:&lt;name&gt;</c>, whose family <c>mcp</c> names its allow-list in
    /// <c>Prism:Agents:Http:Outbound:AllowedHostsByPurpose</c>.</summary>
    internal static string Purpose(McpServerRegistration server) => "mcp:" + server.Name;

    /// <summary>How a stdio server is started: the command the operator listed, with an environment of its own and nothing inherited from the
    /// host's (WP-9.4, R-17): the minimum a process needs (<see cref="MinimalEnvironment"/>) and the registration's variables, each a secret
    /// fetched now, in the registration's credential scope.</summary>
    internal async Task<StdioClientTransportOptions> StdioOptionsAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        if (McpServerPolicy.StdioProblem(server.Command, options.Value) is { } problem)
        {
            throw new PermanentPortException(problem);
        }

        var environment = MinimalEnvironment();
        foreach (var (variable, value) in await RevealAsync(tenant, server, server.Environment, "environment variables", ct))
        {
            environment[variable] = value;
        }

        return new StdioClientTransportOptions
        {
            Name = server.Name,
            Command = server.Command!,
            Arguments = [.. server.Arguments],
            InheritEnvironmentVariables = false,
            EnvironmentVariables = environment,
        };
    }

    /// <summary>The variables of the host's environment a stdio server is given: <c>PATH</c> and <c>HOME</c>, and on Windows what a process needs
    /// to start and find its profile and temporary folder. Nothing else: no credential, token or proxy setting of the host reaches the server.</summary>
    internal static Dictionary<string, string?> MinimalEnvironment()
    {
        // Taken from the SDK's curated set of the host's variables, which reads the process's environment for exactly this use.
        string[] names = OperatingSystem.IsWindows() ? ["PATH", "PATHEXT", "SYSTEMROOT", "SYSTEMDRIVE", "TEMP", "USERPROFILE"] : ["PATH", "HOME"];
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var environment = new Dictionary<string, string?>(comparer);
        foreach (var (name, value) in StdioClientTransportOptions.GetDefaultEnvironmentVariables())
        {
            if (names.Contains(name, comparer) && !string.IsNullOrEmpty(value))
            {
                environment[name] = value;
            }
        }

        return environment;
    }

    private async Task<Dictionary<string, string>> RevealAsync(TenantId tenant, McpServerRegistration server, IReadOnlyDictionary<string, string> references, string what,
        CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (references.Count == 0)
        {
            return values;
        }

        var secrets = services.GetService<ISecretProvider>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            $"The MCP server '{server.Name}' takes secret {what}, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        TenantId? scope = server.CredentialScope == McpCredentialScope.Tenant ? tenant : null;
        foreach (var (name, reference) in references)
        {
            var value = await secrets.GetAsync(new SecretReference(reference), scope, ct);
            values[name] = value.Reveal();
        }

        return values;
    }
}
