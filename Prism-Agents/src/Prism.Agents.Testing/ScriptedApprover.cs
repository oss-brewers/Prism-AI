namespace Prism.Agents.Testing;

/// <summary>Decides approval requests by a script, in order (design 13, section 4; EVL-5): approve, reject with a reason, modify the
/// arguments, or never answer. A decision scripted for a tool is used for that tool's requests only; one scripted for no tool, for any.</summary>
public sealed class ScriptedApprover
{
    private readonly List<ScriptedApproval> _script = [];
    private readonly List<string> _requests = [];
    private readonly Lock _gate = new();

    /// <summary>The tools whose requests were decided or awaited, in order.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The decisions not yet used.</summary>
    public int Remaining
    {
        get
        {
            lock (_gate)
            {
                return _script.Count;
            }
        }
    }

    /// <summary>Scripts an approval.</summary>
    /// <param name="tool">The tool; any when null.</param>
    /// <returns>This approver.</returns>
    public ScriptedApprover Approve(string? tool = null) => Add(new(ScriptedApprovalKind.Approve, tool));

    /// <summary>Scripts a rejection.</summary>
    /// <param name="reason">The reason the model is given.</param>
    /// <param name="tool">The tool; any when null.</param>
    /// <returns>This approver.</returns>
    public ScriptedApprover Reject(string reason, string? tool = null) => Add(new(ScriptedApprovalKind.Reject, tool, reason ?? throw new ArgumentNullException(nameof(reason))));

    /// <summary>Scripts an approval with changed arguments.</summary>
    /// <param name="arguments">The arguments the call runs with.</param>
    /// <param name="tool">The tool; any when null.</param>
    /// <returns>This approver.</returns>
    public ScriptedApprover Modify(IReadOnlyDictionary<string, object?> arguments, string? tool = null) =>
        Add(new(ScriptedApprovalKind.Modify, tool, Arguments: arguments ?? throw new ArgumentNullException(nameof(arguments))));

    /// <summary>Scripts a request that is never answered.</summary>
    /// <param name="tool">The tool; any when null.</param>
    /// <returns>This approver.</returns>
    public ScriptedApprover Never(string? tool = null) => Add(new(ScriptedApprovalKind.Never, tool));

    /// <summary>Decides a request for a tool: the first scripted decision for that tool or for any tool. A decision to never answer waits until
    /// <paramref name="cancellationToken"/> is cancelled.</summary>
    /// <param name="tool">The tool whose call needs approval.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The decision.</returns>
    /// <exception cref="InvalidOperationException">No decision is scripted for the tool.</exception>
    public async ValueTask<ScriptedApproval> DecideAsync(string tool, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        ScriptedApproval decision;
        lock (_gate)
        {
            _requests.Add(tool);
            var index = _script.FindIndex(d => d.Tool is null || string.Equals(d.Tool, tool, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new InvalidOperationException($"The approver has no decision scripted for a call of '{tool}' (request #{_requests.Count}).");
            }

            decision = _script[index];
            _script.RemoveAt(index);
        }

        if (decision.Kind == ScriptedApprovalKind.Never)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        return decision;
    }

    private ScriptedApprover Add(ScriptedApproval decision)
    {
        lock (_gate)
        {
            _script.Add(decision);
        }

        return this;
    }
}
