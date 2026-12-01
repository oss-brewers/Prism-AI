using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Agents;

/// <summary>The tools an Agent node asks for: each as its configuration gives it, a name and its settings.</summary>
/// <param name="Workspace">The run's workspace.</param>
/// <param name="Run">The run, when there is one.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Tools">The configured tools: catalogue tools and MCP tools, each an object with at least a <c>name</c>.</param>
public sealed record AgentToolRequest(WorkspaceId Workspace, RunId? Run, string NodeId, IReadOnlyList<JsonElement> Tools)
{
    /// <summary>The user the run acts for, when there is one.</summary>
    public UserId? User { get; init; }

    /// <summary>Where the tools register the sources they retrieve, for the node's citations.</summary>
    public RunSourceCollector? Sources { get; init; }
}

/// <summary>
/// Creates the tools an Agent node is configured with (design document 04, section 8). The tool framework of WP-6.8
/// implements it with the catalogue, the credentials and the guarded HTTP client; until one is registered, a node that
/// names a tool fails.
/// </summary>
public interface IAgentToolSource
{
    /// <summary>The tools of the request, one or more per configured tool.</summary>
    ValueTask<IReadOnlyList<AITool>> CreateAsync(AgentToolRequest request, CancellationToken cancellationToken);
}

/// <summary>Limits each call of a tool to a time: a call that takes longer is cancelled, and the model is told so.</summary>
public static class ToolTimeouts
{
    /// <summary>The functions among the tools, each limited to the time; the other tools unchanged.</summary>
    public static IReadOnlyList<AITool> Apply(IEnumerable<AITool> tools, TimeSpan timeout, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        if (timeout <= TimeSpan.Zero)
        {
            return [.. tools];
        }

        return [.. tools.Select(tool => tool is AIFunction function ? new TimedFunction(function, timeout, timeProvider ?? TimeProvider.System) : tool)];
    }

    private sealed class TimedFunction(AIFunction inner, TimeSpan timeout, TimeProvider timeProvider) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            using var limit = new CancellationTokenSource(timeout, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            try
            {
                return await base.InvokeCoreAsync(arguments, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return $"The tool {Name} did not answer within {timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} seconds.";
            }
        }
    }
}
