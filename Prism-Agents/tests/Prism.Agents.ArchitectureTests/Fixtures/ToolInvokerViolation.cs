using Microsoft.Extensions.AI;

namespace Prism.Agents.ArchitectureTests.Fixtures;

/// <summary>A deliberate violation of the single-invoker rule, for <see cref="SingleInvokerRuleTests"/> only: a tool called around the pipeline.</summary>
public static class InvokesATool
{
    public static async Task<object?> CallAsync(AIFunction tool, CancellationToken ct) => await tool.InvokeAsync(new AIFunctionArguments(), ct);
}
