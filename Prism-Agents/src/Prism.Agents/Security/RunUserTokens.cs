using System.Collections.Concurrent;
using Prism.Agents.Hosting;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>The tokens of the runs this process started, by audience, as their requests gave them (<c>RunRequest.UserTokens</c>; design 07,
/// section 6.3; CTX-5): held in memory only, never in a journal, checkpoint or event, and dropped when the run ends: by the stepper once the
/// context providers have been told what a finished run said, and on the lifecycle event of a run that failed or was cancelled. A run resumed by another
/// process has none here, and a connection asks the host's <see cref="IUserTokenProvider"/> for a fresh one.</summary>
internal sealed class RunUserTokens : IRunTokens, IRunLifecycleHandler
{
    // The most runs whose tokens are held; beyond it the oldest are dropped, and such a run asks the host's provider instead.
    private const int MaxHeld = 16_384;

    private readonly ConcurrentDictionary<(TenantId Tenant, RunId Run), IReadOnlyDictionary<string, string>> _held = new();
    private readonly ConcurrentQueue<(TenantId Tenant, RunId Run)> _order = new();

    /// <summary>Holds the tokens of a run's request.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="tokens">The tokens, by audience.</param>
    public void Hold(TenantId tenant, RunId run, IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0)
        {
            return;
        }

        if (_held.TryAdd((tenant, run), new Dictionary<string, string>(tokens, StringComparer.Ordinal)))
        {
            _order.Enqueue((tenant, run));
            while (_held.Count > MaxHeld && _order.TryDequeue(out var oldest))
            {
                _held.TryRemove(oldest, out _);
            }
        }
    }

    /// <summary>Drops the tokens of a run.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    public void Release(TenantId tenant, RunId run) => _held.TryRemove((tenant, run), out _);

    /// <inheritdoc />
    public string? Find(TenantId tenant, RunId run, string audience) =>
        _held.TryGetValue((tenant, run), out var tokens) && tokens.TryGetValue(audience, out var token) ? token : null;

    /// <inheritdoc />
    public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        // A completed run's tokens are dropped by the stepper after its providers have stored what it said, which may follow this event.
        if (lifecycleEvent.Kind is RunLifecycleKind.Failed or RunLifecycleKind.Cancelled)
        {
            Release(lifecycleEvent.Tenant, lifecycleEvent.Run);
        }

        return ValueTask.CompletedTask;
    }
}
