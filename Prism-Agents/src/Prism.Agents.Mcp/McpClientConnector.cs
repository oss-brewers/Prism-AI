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
/// the address at every connection (SEC-11); over stdio only when the operator allows it and lists the command. The header secrets are fetched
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
            if (McpServerPolicy.StdioProblem(server.Command, options.Value) is { } problem)
            {
                throw new PermanentPortException(problem);
            }

            transport = new StdioClientTransport(new StdioClientTransportOptions { Name = server.Name, Command = server.Command!, Arguments = [.. server.Arguments] }, factory);
        }
        else
        {
            var url = server.Url ?? throw new PermanentPortException($"The MCP server '{server.Name}' has no address.");
            var headers = await HeadersAsync(tenant, server, ct);
            var client = services.GetRequiredService<IGuardedHttpClientFactory>().CreateClient("mcp:" + server.Name);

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

    private async Task<Dictionary<string, string>> HeadersAsync(TenantId tenant, McpServerRegistration server, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (server.Headers.Count == 0)
        {
            return headers;
        }

        var secrets = services.GetService<ISecretProvider>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            $"The MCP server '{server.Name}' sends secret headers, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        TenantId? scope = server.CredentialScope == McpCredentialScope.Tenant ? tenant : null;
        foreach (var (header, reference) in server.Headers)
        {
            var value = await secrets.GetAsync(new SecretReference(reference), scope, ct);
            headers[header] = value.Reveal();
        }

        return headers;
    }
}
