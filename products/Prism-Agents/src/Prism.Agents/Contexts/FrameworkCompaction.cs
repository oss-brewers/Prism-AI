#pragma warning disable MAAI001 // The framework's compaction strategies are marked experimental; this file is the one place that reaches them (design 07, section 3).

using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Contexts;

/// <summary>The one adapter of the framework's compaction strategies (design 07, section 3): each is converted to an <see cref="IChatReducer"/>
/// with <c>AsChatReducer</c>, and no other file and no public type mentions them, so that a change to them in a later framework version
/// changes this file and nothing else. This is Prism-RAG's <c>CompactionSelector</c>, moved. Every strategy here keeps a tool call with its
/// results, since the framework groups them.</summary>
internal static class FrameworkCompaction
{
    /// <summary>Keeps the most recent turns.</summary>
    /// <param name="keepTurns">The turns to keep.</param>
    /// <returns>The reducer.</returns>
    public static IChatReducer SlidingWindow(int keepTurns) =>
        new SlidingWindowCompactionStrategy(CompactionTriggers.TurnsExceed(keepTurns), keepTurns).AsChatReducer();

    /// <summary>Summarises the oldest groups with a model while the history is above the target.</summary>
    /// <param name="summarizer">The client that writes the summary.</param>
    /// <param name="tokenTarget">The tokens the history should come within.</param>
    /// <param name="keepRecent">The most recent groups kept as they are.</param>
    /// <returns>The reducer.</returns>
    public static IChatReducer Summarization(IChatClient summarizer, int tokenTarget, int keepRecent) =>
        new LatestTurnKept(tokenTarget, target => new SummarizationCompactionStrategy(summarizer, CompactionTriggers.TokensExceed(target), keepRecent).AsChatReducer());

    /// <summary>The default pipeline: shortened tool results, a summary where a model is given, a window of turns, then truncation, each while
    /// the history is above the target.</summary>
    /// <param name="tokenTarget">The tokens the history should come within.</param>
    /// <param name="summarizer">The client that writes summaries; none to skip that step.</param>
    /// <returns>The reducer.</returns>
    public static IChatReducer Automatic(int tokenTarget, IChatClient? summarizer) => new LatestTurnKept(tokenTarget, target =>
    {
        var over = CompactionTriggers.TokensExceed(target);
        var steps = new List<CompactionStrategy> { new ToolResultCompactionStrategy(over, 2) };
        if (summarizer is not null)
        {
            steps.Add(new SummarizationCompactionStrategy(summarizer, over, 4));
        }

        steps.Add(new SlidingWindowCompactionStrategy(over, 1));
        steps.Add(new TruncationCompactionStrategy(over, 1));
        return new PipelineCompactionStrategy(steps).AsChatReducer();
    });

    /// <summary>Keeps the latest turn, from the most recent user message to the end, as it is, and reduces what comes before it to the target
    /// less the turn's own size: the framework's token-driven strategies keep their most recent groups, which need not include the question
    /// (MEM-3).</summary>
    private sealed class LatestTurnKept(int tokenTarget, Func<int, IChatReducer> reducer) : IChatReducer
    {
        public async Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken)
        {
            var list = messages as IList<ChatMessage> ?? [.. messages];
            var start = -1;
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Role == ChatRole.User)
                {
                    start = i;
                    break;
                }
            }

            if (start <= 0)
            {
                return start == 0 ? list : await reducer(tokenTarget).ReduceAsync(list, cancellationToken);
            }

            var turn = list.Skip(start).ToList();
            var size = turn.Sum(m => ContextBlock.Estimate(m.Text));
            var earlier = await reducer(Math.Max(1, tokenTarget - size)).ReduceAsync(list.Take(start).ToList(), cancellationToken);
            return [.. earlier, .. turn];
        }
    }
}
