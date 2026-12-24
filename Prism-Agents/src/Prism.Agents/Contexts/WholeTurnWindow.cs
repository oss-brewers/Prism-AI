using Microsoft.Extensions.AI;

namespace Prism.Agents.Contexts;

/// <summary>The built-in window strategy that takes the place of a strategy whose result failed the integrity check (design 07, section 3): it
/// removes whole turns from the oldest, a turn being a user message and everything up to the next, so it cannot separate a call from its result.
/// System messages at the start are kept, and so is the last turn, whatever its size.</summary>
internal static class WholeTurnWindow
{
    /// <summary>The history with its oldest turns removed until it fits.</summary>
    /// <param name="history">The history.</param>
    /// <param name="fits">Whether a history fits.</param>
    /// <returns>The shortest suffix of whole turns that fits, or the last turn.</returns>
    public static IReadOnlyList<ChatMessage> Reduce(IReadOnlyList<ChatMessage> history, Func<IReadOnlyList<ChatMessage>, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(fits);
        var system = history.TakeWhile(m => m.Role == ChatRole.System).ToList();
        var rest = history.Skip(system.Count).ToList();
        var starts = rest.Select((m, i) => (m, i)).Where(p => p.m.Role == ChatRole.User).Select(p => p.i).ToList();
        if (starts.Count == 0 || starts[0] != 0)
        {
            // Messages before the first user message belong to no turn of their own: they go with the first.
            starts.Insert(0, 0);
            starts = [.. starts.Distinct()];
        }

        IReadOnlyList<ChatMessage> candidate = history;
        foreach (var start in starts)
        {
            candidate = [.. system, .. rest.Skip(start)];
            if (fits(candidate))
            {
                return candidate;
            }
        }

        return candidate;
    }
}
