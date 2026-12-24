using System.Text.Json;
using Prism.Agents.Tools;

namespace Prism.Agents.Storage;

/// <summary>A call that a model's response requested, with its verdict, recorded with the response (design 02, section 6, T1).</summary>
public sealed record ToolCallRecord
{
    /// <summary>The provider's identifier of the call, stable across a resume (STA-4).</summary>
    public required string CallId { get; init; }

    /// <summary>The call's place in the response.</summary>
    public int Ordinal { get; init; }

    /// <summary>The tool's name.</summary>
    public required string Tool { get; init; }

    /// <summary>The tool's risk class.</summary>
    public ToolRisk Risk { get; init; }

    /// <summary>Where the call came from.</summary>
    public ToolCallOrigin Origin { get; init; }

    /// <summary>The arguments, as the model gave them.</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>The arguments the call runs with, where screening changed them (a before-call hook or a tool-call guardrail; design 06,
    /// section 3); the model's when null.</summary>
    public JsonElement? EffectiveArguments { get; init; }

    /// <summary>What screening decided.</summary>
    public ToolVerdict Verdict { get; init; }

    /// <summary>Why, for a denial or an approval.</summary>
    public string? VerdictReason { get; init; }

    /// <summary>The reference of the approval request.</summary>
    public string? ApprovalRef { get; init; }

    /// <summary>The terms of the approval the call waits for (WP-4.6): who may decide, how, until when, and why. No content.</summary>
    public Approvals.ApprovalTerms? Approval { get; init; }
}
