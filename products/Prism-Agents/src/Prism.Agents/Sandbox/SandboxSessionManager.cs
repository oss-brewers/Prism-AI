using System.Collections.Concurrent;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox;

/// <summary>The sandbox of a session across the tool calls of its runs (design 10, section 3; SBX-4): what the code tool asks for a sandbox. A
/// provider that declares <see cref="SandboxCapabilities.Sessions"/> keeps the sandbox of a tenant and a session between acquisitions, so that
/// files and what programs defined persist, until its idle limit, its maximum age, or the end of the session; it is never given to another
/// session or tenant, since the tenant and the session are its key. This manager acquires through the policy evaluator, so every acquisition is
/// checked against the policy in effect, and states when the state of a session was lost: when the session had a sandbox with state, in this
/// process or, as the caller says, in another before the run resumed here, and the sandbox it gets is new. It ends a session on every provider.</summary>
internal sealed class SandboxSessionManager(SandboxPolicyEvaluator evaluator, IEnumerable<ISandboxProvider> providers, TimeProvider time)
{
    /// <summary>What the model is told when a session's sandbox was reset.</summary>
    public const string ResetNotice = "The sandbox of this session was reset, so what earlier programs kept in memory (variables, imports, open files) is gone, "
        + "and so are the files they left in the work folder unless they were stored; run again what this program needs.";

    // How long the manager remembers that a session had a sandbox, and how many sessions it remembers at most.
    private static readonly TimeSpan Remembered = TimeSpan.FromDays(1);
    private const int MaxRemembered = 100_000;
    private readonly IReadOnlyList<ISandboxProvider> _providers = [.. providers];
    private readonly ConcurrentDictionary<(TenantId Tenant, SessionId Session), DateTimeOffset> _sessions = new();

    /// <summary>How many sessions the manager remembers.</summary>
    public int Count => _sessions.Count;

    /// <summary>Acquires the session's sandbox under the policy in effect (<see cref="SandboxPolicyEvaluator.AcquireAsync"/>), and says whether
    /// the session's state was lost.</summary>
    /// <param name="request">The tenant, the session, the language and the agent's policy, and whether code ran in the session before.</param>
    /// <param name="ct">Cancels the acquisition.</param>
    /// <returns>The sandbox, which the caller disposes of after each tool call; the provider keeps it for the session.</returns>
    public async ValueTask<SandboxAcquisition> AcquireAsync(SandboxAcquireRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var acquisition = await evaluator.AcquireAsync(request, ct).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var key = (request.Tenant, request.Session);
        var known = _sessions.TryGetValue(key, out var seen) && now - seen < Remembered;
        _sessions[key] = now;
        Prune(now);
        return acquisition.Sandbox.IsNew && (known || request.HadExecutions)
            ? acquisition with { StateLost = true, Notice = ResetNotice }
            : acquisition;
    }

    /// <summary>Ends a session (design 10, section 3): every provider destroys the sandboxes it keeps for it, with their files.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>Whether any provider kept a sandbox for the session.</returns>
    public async ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        _sessions.TryRemove((tenant, session), out _);
        var ended = false;
        foreach (var provider in _providers)
        {
            ended |= await provider.EndSessionAsync(tenant, session, ct).ConfigureAwait(false);
        }

        return ended;
    }

    // Forgets the sessions not seen for a day, and the oldest beyond the bound, so that memory stays bounded.
    private void Prune(DateTimeOffset now)
    {
        if (_sessions.Count <= MaxRemembered / 2)
        {
            return;
        }

        foreach (var stale in _sessions.Where(s => now - s.Value >= Remembered).Select(s => s.Key).ToList())
        {
            _sessions.TryRemove(stale, out _);
        }

        foreach (var oldest in _sessions.OrderBy(s => s.Value).Take(Math.Max(0, _sessions.Count - MaxRemembered)).Select(s => s.Key).ToList())
        {
            _sessions.TryRemove(oldest, out _);
        }
    }
}
