using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Guardrails;

/// <summary>The input as an input guardrail judges it (design 06, section 9).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run that is being started.</param>
/// <param name="Agent">The agent.</param>
/// <param name="Messages">The input's messages, in order.</param>
/// <param name="User">The user the run acts for.</param>
public sealed record InputGuardrailContext(TenantId Tenant, RunId Run, string Agent, IReadOnlyList<ChatMessage> Messages, RunPrincipal? User)
{
    /// <summary>The text of the input's messages, one message per line.</summary>
    public string Text => string.Join('\n', Messages.Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t)));
}

/// <summary>A tool call as a tool-call guardrail judges it (design 06, section 9).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent.</param>
/// <param name="Step">The step.</param>
/// <param name="CallId">The call.</param>
/// <param name="Tool">The tool's descriptor.</param>
/// <param name="Arguments">The arguments, as the stages before the guardrail left them.</param>
/// <param name="User">The user the run acts for.</param>
public sealed record ToolCallGuardrailContext(TenantId Tenant, RunId Run, string Agent, int Step, string CallId, ToolDescriptor Tool, JsonElement Arguments,
    RunPrincipal? User);

/// <summary>A run's final answer as an output guardrail judges it (design 06, section 9).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent.</param>
/// <param name="Step">The step that answered.</param>
/// <param name="Output">The answer's text.</param>
/// <param name="StructuredOutput">The structured output, for an agent that produces one.</param>
/// <param name="User">The user the run acts for.</param>
public sealed record OutputGuardrailContext(TenantId Tenant, RunId Run, string Agent, int Step, string? Output, JsonElement? StructuredOutput, RunPrincipal? User);
