using System.Collections.Frozen;
using System.Text.Json;

namespace Prism.Studio.Canvas.Validation;

/// <summary>How serious a finding is.</summary>
public enum FindingSeverity
{
    /// <summary>Stops a publication.</summary>
    Error,

    /// <summary>Shown; does not stop a publication.</summary>
    Warning,

    /// <summary>For information.</summary>
    Info,
}

/// <summary>A problem of a draft (L01, section 4): keys and arguments, not text, so that the server and the client render the same words.</summary>
public sealed record Finding(string Code, FindingSeverity Severity, string? NodeId, string Pointer, string MessageKey)
{
    /// <summary>The message's arguments.</summary>
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The key of how to fix it.</summary>
    public string? FixKey { get; init; }

    /// <summary>Another node it concerns.</summary>
    public string? RelatedNodeId { get; init; }
}

/// <summary>The policy in force, as validation pass 6 asks it about what a document names (L03, section 3.1; L08, section 4.3). The Workspaces
/// module answers from the same rules that judge a published plan, so that a draft and its plan are judged by one function. Each answer is
/// the policy's findings, with the rule and its values in their arguments; empty when the policy allows it.</summary>
public interface IPolicyJudge
{
    /// <summary>A model target: <c>connection/model</c>, <c>route:name</c> or <c>default:kind</c> (<c>CNV-601</c>).</summary>
    IReadOnlyList<Finding> Model(string target);

    /// <summary>A tool of the catalogue, by name, with its risk (<c>CNV-602</c>).</summary>
    IReadOnlyList<Finding> Tool(string name, string risk);

    /// <summary>An MCP server's host (<c>CNV-603</c>).</summary>
    IReadOnlyList<Finding> McpServer(string host);

    /// <summary>A sandbox profile: its isolation and limits (<c>CNV-604</c>).</summary>
    IReadOnlyList<Finding> Sandbox(string profile, string isolation, JsonElement limits);

    /// <summary>Limits a design or an agent sets (<c>CNV-605</c>).</summary>
    IReadOnlyList<Finding> Limits(LimitSettings limits);

    /// <summary>The guardrails every agent of the workspace must have (<c>CNV-606</c>).</summary>
    IReadOnlyList<string> RequiredGuardrails { get; }

    /// <summary>A context binding a design attaches (<c>CNV-607</c>).</summary>
    IReadOnlyList<Finding> Context(string binding);

    /// <summary>A host an HTTP request or an HTTP tool addresses (<c>CNV-608</c>).</summary>
    IReadOnlyList<Finding> Host(string host);
}
