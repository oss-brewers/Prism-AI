namespace Prism.Agents.Testing;

/// <summary>One scripted decision of a <see cref="ScriptedApprover"/>.</summary>
/// <param name="Kind">How the request is decided.</param>
/// <param name="Tool">The tool whose requests it decides; any tool when null.</param>
/// <param name="Reason">The reason of a rejection.</param>
/// <param name="Arguments">The changed arguments of a modification.</param>
public sealed record ScriptedApproval(ScriptedApprovalKind Kind, string? Tool = null, string? Reason = null, IReadOnlyDictionary<string, object?>? Arguments = null);
