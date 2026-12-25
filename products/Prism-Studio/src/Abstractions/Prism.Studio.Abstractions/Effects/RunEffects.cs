namespace Prism.Studio.Effects;

/// <summary>Where an effect outside a run stands.</summary>
public enum EffectState
{
    /// <summary>Begun, and not known to have finished.</summary>
    Begun,

    /// <summary>Finished.</summary>
    Completed,
}

/// <summary>The runtime pack's ledger of effects outside a run (L05, section 5): a node or a tool that changes anything outside the run begins
/// its effect here first, so that a step replayed after a crash finds the effect it began. It is outside the workflow's state on purpose.</summary>
public interface IRunEffectLedger
{
    /// <summary>Begins an effect; false when it was begun before, which the caller treats as uncertain.</summary>
    ValueTask<bool> BeginAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct);

    /// <summary>Records that an effect finished.</summary>
    ValueTask CompleteAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct);

    /// <summary>Where an effect stands; null when it was never begun.</summary>
    ValueTask<EffectState?> FindAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct);
}

/// <summary>The keys of effects, which are also sent to the target as its idempotency key (L05, section 5).</summary>
public static class IdempotencyKeys
{
    /// <summary>The key of a node's effect: <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;/&lt;call&gt;</c>.</summary>
    public static string For(RunId run, string node, int step, int call)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        ArgumentOutOfRangeException.ThrowIfNegative(call);
        return $"{run.Value}/{node}/{step}/{call}";
    }
}
