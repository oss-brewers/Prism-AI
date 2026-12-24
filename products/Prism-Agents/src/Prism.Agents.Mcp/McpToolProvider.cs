using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Mcp;

/// <summary>The tools of one MCP server as a tool provider (design 06, sections 1 and 7; TOOL-5): each tool the server lists, that its
/// registration allows and enables, is described with its risk class, its timeout and its result limits, under the name
/// <c>&lt;server&gt;__&lt;tool&gt;</c>, with the server's description delimited as data; an agent takes them with <c>AddTools(provider)</c>, and the
/// tool pipeline invokes them like any other tool. The descriptors are those the server listed when the provider was made. For a run, the
/// functions are made on the connection of the run's tenant, from the list that connection gives: a tool the server no longer lists fails its
/// call, and a list that differs from the registration's pin withholds every tool of the server until the pin is renewed.</summary>
public sealed class McpToolProvider : IToolProvider
{
    private readonly McpConnectionPool _pool;
    private readonly IReadOnlyList<ToolDescriptor> _descriptors;
    private readonly IReadOnlyDictionary<string, string> _serverNames;

    private McpToolProvider(McpServerRegistration server, McpConnectionPool pool, IReadOnlyList<ToolDescriptor> descriptors, IReadOnlyDictionary<string, string> serverNames,
        string toolsHash)
    {
        Server = server;
        _pool = pool;
        _descriptors = descriptors;
        _serverNames = serverNames;
        ToolsHash = toolsHash;
    }

    /// <summary>The prefix of the provider's name: an MCP provider is named <c>mcp:&lt;server&gt;</c>.</summary>
    public const string NamePrefix = "mcp:";

    /// <inheritdoc />
    public string Name => NamePrefix + Server.Name;

    /// <summary>The server's registration.</summary>
    public McpServerRegistration Server { get; }

    /// <summary>The hash of the tool list the provider was made from (<c>sha256:</c> and 64 hexadecimal digits): the value an operator sets as the pin once
    /// the list is reviewed.</summary>
    public string ToolsHash { get; }

    /// <summary>Whether the list the server gave differs from the registration's pin, so that the provider describes no tool.</summary>
    public bool Withheld => !ToolPinning.Accepts(Server, ToolsHash);

    /// <summary>Makes the provider of a server's tools: checks the registration and its address, connects as the tenant, and lists the tools now.</summary>
    /// <param name="server">The server's registration.</param>
    /// <param name="pool">The connections, from <c>AddMcpTools</c>.</param>
    /// <param name="tenant">The tenant whose connection lists the tools.</param>
    /// <param name="ct">Cancels the listing.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="AgentConfigurationException">The registration is not valid, each problem with its setting.</exception>
    /// <exception cref="OutboundBlockedException">The outbound guard refuses the server's address.</exception>
    /// <exception cref="TransientPortException">The server cannot be reached.</exception>
    public static async Task<McpToolProvider> CreateAsync(McpServerRegistration server, McpConnectionPool pool, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(pool);
        var options = pool.Options.Value;
        if (McpServerPolicy.Problems(server, options) is { Count: > 0 } problems)
        {
            throw new AgentConfigurationException(problems);
        }

        try
        {
            await McpServerPolicy.CheckAddressAsync(server, pool.Outbound, ct);
        }
        catch (OutboundBlockedException blocked)
        {
            await pool.RecordBlockedAsync(tenant, server, blocked);
            throw;
        }

        pool.WarnOfPlainText(server);
        IReadOnlyList<Tool> tools;
        try
        {
            tools = await pool.ToolsAsync(tenant, server, ct);
        }
        catch (ToolException failure) when (failure.InnerException is OutboundBlockedException blocked)
        {
            throw blocked;
        }
        catch (ToolException failure)
        {
            throw new TransientPortException(failure.Message, failure);
        }

        var hash = ToolPinning.Hash(tools);
        var (descriptors, names) = ToolPinning.Accepts(server, hash) ? Describe(server, tools, options) : ([], new Dictionary<string, string>(StringComparer.Ordinal));
        return new McpToolProvider(server, pool, descriptors, names, hash);
    }

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => _descriptors;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tools = await _pool.ToolsAsync(context.Tenant, Server, ct);
        if (!ToolPinning.Accepts(Server, ToolPinning.Hash(tools)))
        {
            throw new ToolException($"The tools of the MCP server '{Server.Name}' differ from those an operator reviewed; they are withheld until the pin is renewed.",
                AgentErrorCodes.ToolNotAvailable);
        }

        var listed = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        return [.. _descriptors.Where(d => listed.Contains(_serverNames[d.Name])).Select(d => new McpToolFunction(_pool, Server, _serverNames[d.Name], d))];
    }

    // The descriptors of the tools the registration allows and enables, in the order of their names; a name that two tools would share after
    // it is made callable is given to the first alone.
    private static (IReadOnlyList<ToolDescriptor> Descriptors, IReadOnlyDictionary<string, string> Names) Describe(McpServerRegistration server, IReadOnlyList<Tool> tools, McpOptions options)
    {
        var descriptors = new List<ToolDescriptor>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tool in tools.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var settings = server.Tools.GetValueOrDefault(tool.Name) ?? new McpToolSettings();
            if (!settings.Enabled || (server.AllowedTools is { } allowed && !allowed.Contains(tool.Name, StringComparer.Ordinal)))
            {
                continue;
            }

            var offered = McpToolNames.Offered(server.Name, tool.Name);
            if (!names.TryAdd(offered, tool.Name))
            {
                continue;
            }

            var descriptor = new ToolDescriptor
            {
                Name = offered,
                Description = McpDescriptions.Delimit(server.Name, tool.Name, tool.Description, options.MaxDescriptionLength),
                ParameterSchema = tool.InputSchema.ValueKind == System.Text.Json.JsonValueKind.Object ? tool.InputSchema.Clone() : System.Text.Json.JsonElement.Parse("""{"type":"object"}"""),
                Risk = RiskOf(server, settings, tool.Annotations),
                Retry = ToolRetryPolicy.None,
            };
            if (settings.Timeout is { } timeout)
            {
                descriptor = descriptor with { Timeout = timeout };
            }

            if (settings.MaxResultBytes is { } limit)
            {
                descriptor = descriptor with { MaxResultBytes = limit };
            }

            if (settings.OnOverflow is { } overflow)
            {
                descriptor = descriptor with { OnOverflow = overflow };
            }

            descriptors.Add(descriptor);
        }

        return (descriptors, names);
    }

    // The operator's class, the tool's own or the server's default; a server's annotation may raise it and never lowers it, since the server is
    // not trusted.
    internal static ToolRisk RiskOf(McpServerRegistration server, McpToolSettings settings, ToolAnnotations? annotations)
    {
        var risk = settings.Risk ?? server.DefaultRisk;
        var annotated = annotations switch
        {
            { DestructiveHint: true } => ToolRisk.Destructive,
            { ReadOnlyHint: false } => ToolRisk.StateChanging,
            _ => ToolRisk.ReadOnly,
        };
        return annotated > risk ? annotated : risk;
    }
}
