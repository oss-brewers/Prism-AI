using Microsoft.Extensions.AI;

namespace Prism.Agents.Contexts;

/// <summary>What a strategy broke in a history (design 07, section 3; MEM-3).</summary>
/// <param name="Kind">What kind of break.</param>
/// <param name="CallId">The call it concerns, where it concerns one.</param>
/// <param name="Detail">What happened, for the log and the error.</param>
internal sealed record ContextViolation(ContextViolationKind Kind, string? CallId, string Detail)
{
    public override string ToString() => Detail;
}

/// <summary>The kinds of break a history can suffer.</summary>
internal enum ContextViolationKind
{
    /// <summary>A function call is kept and its result is not.</summary>
    CallWithoutResult,

    /// <summary>A function result is kept and its call is not.</summary>
    ResultWithoutCall,

    /// <summary>A call's result comes before the message that made the call.</summary>
    ResultBeforeCall,

    /// <summary>The most recent user message is gone.</summary>
    LatestUserMessageMissing,

    /// <summary>The reasoning that accompanied a call in the original is gone from the message that keeps the call.</summary>
    ReasoningDropped,

    /// <summary>The system messages at the start of the history are gone, moved or changed.</summary>
    SystemMessagesChanged,
}

/// <summary>Checks what a context strategy returned against the history it was given (design 07, section 3; MEM-3): every function call has its
/// result and every result its call, a call's results follow the message that made it, the most recent user message is present, the reasoning
/// that a provider requires to accompany a call is kept with it, and system messages at the start stay first and unchanged. A break that the
/// original history already had is not the strategy's and is not reported. The checker never repairs: it reports.</summary>
internal static class ContextIntegrityChecker
{
    /// <summary>The breaks of a reduced history.</summary>
    /// <param name="original">The history the strategy was given.</param>
    /// <param name="reduced">What it returned.</param>
    /// <returns>The breaks; none when the history is whole.</returns>
    public static IReadOnlyList<ContextViolation> Check(IReadOnlyList<ChatMessage> original, IReadOnlyList<ChatMessage> reduced)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(reduced);
        var before = Pairs(original);
        var after = Pairs(reduced);
        var violations = new List<ContextViolation>();
        foreach (var (callId, place) in after.Calls)
        {
            if (!after.Results.TryGetValue(callId, out var result))
            {
                if (!before.Calls.ContainsKey(callId) || before.Results.ContainsKey(callId))
                {
                    violations.Add(new(ContextViolationKind.CallWithoutResult, callId, $"The call '{callId}' is kept and its result is not."));
                }
            }
            else if (result <= place && !(before.Results.TryGetValue(callId, out var was) && before.Calls.TryGetValue(callId, out var made) && was <= made))
            {
                violations.Add(new(ContextViolationKind.ResultBeforeCall, callId, $"The result of the call '{callId}' comes before the message that made the call."));
            }
        }

        foreach (var callId in after.Results.Keys.Where(id => !after.Calls.ContainsKey(id)))
        {
            if (!before.Results.ContainsKey(callId) || before.Calls.ContainsKey(callId))
            {
                violations.Add(new(ContextViolationKind.ResultWithoutCall, callId, $"The result of the call '{callId}' is kept and its call is not."));
            }
        }

        if (original.LastOrDefault(m => m.Role == ChatRole.User) is { } latest && !reduced.Any(m => Same(m, latest)))
        {
            violations.Add(new(ContextViolationKind.LatestUserMessageMissing, null, "The most recent user message is gone."));
        }

        foreach (var message in reduced.Where(m => m.Role == ChatRole.Assistant))
        {
            foreach (var call in message.Contents.OfType<FunctionCallContent>())
            {
                var source = original.FirstOrDefault(m => m.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == call.CallId));
                if (source is not null && source.Contents.OfType<TextReasoningContent>().Any() && !message.Contents.OfType<TextReasoningContent>().Any())
                {
                    violations.Add(new(ContextViolationKind.ReasoningDropped, call.CallId, $"The reasoning that accompanied the call '{call.CallId}' is gone."));
                }
            }
        }

        var system = original.TakeWhile(m => m.Role == ChatRole.System).ToList();
        if (system.Count > 0 && (reduced.Count < system.Count || system.Where((m, i) => !Same(reduced[i], m)).Any()))
        {
            violations.Add(new(ContextViolationKind.SystemMessagesChanged, null, "The system messages at the start of the history are gone, moved or changed."));
        }

        return violations;
    }

    // The place of each call and of each call's result, by call id.
    private static (Dictionary<string, int> Calls, Dictionary<string, int> Results) Pairs(IReadOnlyList<ChatMessage> messages)
    {
        var calls = new Dictionary<string, int>(StringComparer.Ordinal);
        var results = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < messages.Count; i++)
        {
            foreach (var content in messages[i].Contents)
            {
                switch (content)
                {
                    case FunctionCallContent call when call.CallId is { } id:
                        calls.TryAdd(id, i);
                        break;
                    case FunctionResultContent result when result.CallId is { } id:
                        results.TryAdd(id, i);
                        break;
                }
            }
        }

        return (calls, results);
    }

    // The same message: the same object, or the same role and text, since a strategy may copy the messages it keeps.
    private static bool Same(ChatMessage a, ChatMessage b) =>
        ReferenceEquals(a, b) || (a.Role == b.Role && string.Equals(a.Text, b.Text, StringComparison.Ordinal) && a.Contents.Count == b.Contents.Count);
}
