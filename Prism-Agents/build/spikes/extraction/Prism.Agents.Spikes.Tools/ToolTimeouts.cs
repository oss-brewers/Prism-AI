using System.Globalization;
using Microsoft.Extensions.AI;

// Lifted from Prism-RAG src/BuildingBlocks/PrismRag.AI/Agents/AgentTools.cs (ToolTimeouts); only the namespace changed.
namespace Prism.Agents.Spikes.Tools;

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
