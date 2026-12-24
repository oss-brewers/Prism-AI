using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Protocols.A2A;

/// <summary>A remote agent as a tool provider (design 04, section 10.5; ORC-7): one tool, named as the registration names it, that sends the
/// model's message to the remote agent and returns its answer. The remote agent's card is read when the provider is made, as a tenant; what
/// it says is the remote agent's text, delimited as data in the tool's description, so that it cannot alter the calling agent's instructions.
/// An agent takes the tool with <c>AddTools(provider)</c>, and the tool pipeline invokes it like any other: its risk class and approval policy,
/// its time limit, which counts against the calling run's active time, and its result limits. The remote agent is outside the tree of runs and
/// its budget: its spend is bounded by the cost the registration declares (<see cref="A2AAgentRegistration.MaxCostPerCall"/>).</summary>
public sealed class A2AAgentToolProvider : IToolProvider
{
    private static readonly JsonElement Schema = JsonElement.Parse("""
        {"type":"object","properties":{"message":{"type":"string","description":"The request for the remote agent, complete in itself: it sees nothing of this conversation but this text."}},"required":["message"],"additionalProperties":false}
        """);

    private readonly A2AConnector _connector;
    private readonly ToolDescriptor _descriptor;

    private A2AAgentToolProvider(A2AAgentRegistration registration, A2AConnector connector, ToolDescriptor descriptor, string? remoteName)
    {
        Registration = registration;
        _connector = connector;
        _descriptor = descriptor;
        RemoteName = remoteName;
    }

    /// <summary>The prefix of the provider's name: a remote agent's provider is named <c>a2a:&lt;name&gt;</c>.</summary>
    public const string NamePrefix = "a2a:";

    /// <inheritdoc />
    public string Name => NamePrefix + Registration.Name;

    /// <summary>The remote agent's registration.</summary>
    public A2AAgentRegistration Registration { get; }

    /// <summary>The name the remote agent's card gives, as the remote agent wrote it; not trusted.</summary>
    public string? RemoteName { get; }

    /// <summary>Makes the provider of a remote agent: checks the registration, and reads the remote agent's card as the tenant, through the
    /// outbound guard and with the registration's headers.</summary>
    /// <param name="registration">The remote agent's registration.</param>
    /// <param name="services">The host's services, with Prism-Agents' outbound guard (<c>AddPrismAgents</c>) and, for secret headers, an
    /// <c>ISecretProvider</c>. Each call uses them as well.</param>
    /// <param name="tenant">The tenant whose credential reads the card.</param>
    /// <param name="ct">Cancels the reading.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="AgentConfigurationException">The registration is not valid, each problem with its setting.</exception>
    /// <exception cref="OutboundBlockedException">The outbound guard refuses the card's address; recorded in the tenant's audit trail.</exception>
    /// <exception cref="TransientPortException">The card cannot be read.</exception>
    public static async Task<A2AAgentToolProvider> CreateAsync(A2AAgentRegistration registration, IServiceProvider services, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(services);
        if (registration.Validate() is { Count: > 0 } problems)
        {
            throw new AgentConfigurationException(problems);
        }

        var connector = new A2AConnector(registration, services);
        var card = await connector.ReadCardAsync(tenant, ct);
        var descriptor = new ToolDescriptor
        {
            Name = registration.Name,
            Description = A2ADescriptions.Delimit(registration.Name, card),
            ParameterSchema = Schema.Clone(),
            Risk = registration.Risk,
            Timeout = registration.Timeout,
            Retry = ToolRetryPolicy.None,
            MaxResultBytes = registration.MaxResultBytes,
        };
        return new A2AAgentToolProvider(registration, connector, descriptor, card.Name);
    }

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => [_descriptor];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult<IReadOnlyList<AIFunction>>([new A2AAgentFunction(_connector, Registration, _descriptor)]);
    }
}
