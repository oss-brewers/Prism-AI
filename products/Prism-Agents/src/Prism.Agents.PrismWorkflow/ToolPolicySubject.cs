namespace Prism.Agents.PrismWorkflow;

/// <summary>The message type of a tool's gate declaration in the run graph (design 08, section 4.5): <c>tool:&lt;name&gt;</c> and
/// <c>risk:&lt;class&gt;</c> are nodes that Prism AI Workflow lists for a tenant's policy. No message is ever sent to one.</summary>
/// <param name="Subject">The policy subject, such as <c>tool:refund</c>.</param>
public sealed record ToolPolicySubject(string Subject);
