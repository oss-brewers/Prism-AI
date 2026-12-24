using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Internal;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Hooks;

/// <summary>What a run hook is told about the run (design 04, section 8).</summary>
public sealed record RunHookContext
{
    private readonly IReadOnlyList<ChatMessage> _input = [];

    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The run's session.</summary>
    public required SessionId Session { get; init; }

    /// <summary>The end user the run acts for; null for an anonymous run.</summary>
    public UserId? User { get; init; }

    /// <summary>The agent of the run, at the run's version.</summary>
    public required AgentDefinition Agent { get; init; }

    /// <summary>The run's input: for a before-run hook, as the hooks before it left it.</summary>
    public IReadOnlyList<ChatMessage> Input { get => _input; init => _input = Frozen.List(value); }

    /// <summary>Whether the run is a dry run (AGT-17).</summary>
    public bool DryRun { get; init; }

    /// <summary>The host's services.</summary>
    public required IServiceProvider Services { get; init; }
}

/// <summary>What a model-call hook is told about the call (design 04, section 8).</summary>
public sealed record ModelCallHookContext
{
    private readonly IReadOnlyList<ChatMessage> _messages = [];

    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The agent whose step makes the call.</summary>
    public required AgentDefinition Agent { get; init; }

    /// <summary>The step.</summary>
    public required int Step { get; init; }

    /// <summary>The messages the model is to be sent, as the hooks before this one left them.</summary>
    public IReadOnlyList<ChatMessage> Messages { get => _messages; init => _messages = Frozen.List(value); }

    /// <summary>The options of the call, as the hooks before this one left them. A hook that changes them returns a copy.</summary>
    public ChatOptions? Options { get; init; }

    /// <summary>The host's services.</summary>
    public required IServiceProvider Services { get; init; }
}

/// <summary>What a tool-call hook is told about the call (design 04, section 8).</summary>
public sealed record ToolCallHookContext
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The agent whose step requested the call.</summary>
    public required AgentDefinition Agent { get; init; }

    /// <summary>The step.</summary>
    public required int Step { get; init; }

    /// <summary>The provider's identifier of the call.</summary>
    public required string CallId { get; init; }

    /// <summary>The tool the call names.</summary>
    public required string Tool { get; init; }

    /// <summary>The tool's risk class.</summary>
    public ToolRisk Risk { get; init; }

    /// <summary>The arguments: for a before-call hook, as the hooks before it left them; for an after-call hook, those the tool ran with.</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>The host's services.</summary>
    public required IServiceProvider Services { get; init; }
}
