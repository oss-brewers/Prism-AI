using System.Collections.Concurrent;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>Whether the policy in force in a workspace allows a host at run time (L08, section 4.4, the last row): the judgement publication
/// makes of an <c>http-request</c> node and an HTTP tool (<c>CNV-608</c>, <see cref="PolicyJudge.Host"/>), over the deployment's policy and the
/// workspace's combined, so that a flow published before the policy narrowed is refused the host when it runs. The policy of a workspace is
/// read once and kept for <see cref="Refresh"/>: a change holds at run time within that time. A read that fails falls back on the policy read
/// last, and without one the question fails with the read, so that a host is never allowed because the policy could not be read.</summary>
public sealed class WorkspaceHostPolicy
{
    /// <summary>How long a workspace's policy is kept before it is read again.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<WorkspaceId, (EffectivePolicy Policy, DateTimeOffset ReadAt)> _read = new();
    private readonly Func<WorkspaceId, CancellationToken, ValueTask<EffectivePolicy>> _policies;
    private readonly TimeProvider _time;

    /// <summary>Over the workspaces' policies in Studio's database.</summary>
    public WorkspaceHostPolicy(PostgreSqlPolicyStore store, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        _policies = store.GetEffectiveAsync;
        _time = time;
    }

    /// <summary>Over the deployment's policy alone, where a workspace's own cannot be read (a runtime that does not reach Studio's schema): the
    /// hosts the deployment allows hold, and a workspace's narrowing of them does not.</summary>
    public WorkspaceHostPolicy(DeploymentPolicy deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var bounds = PolicyCombiner.Combine(deployment, new WorkspacePolicy(), 0);
        _policies = (_, _) => ValueTask.FromResult(bounds);
        _time = TimeProvider.System;
    }

    /// <summary>Whether the workspace's policy in force allows the host.</summary>
    public async ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new PolicyJudge(await PolicyAsync(workspace, ct)).Host(host).Count == 0;
    }

    private async ValueTask<EffectivePolicy> PolicyAsync(WorkspaceId workspace, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var known = _read.TryGetValue(workspace, out var kept);
        if (known && now - kept.ReadAt < Refresh)
        {
            return kept.Policy;
        }

        try
        {
            var policy = await _policies(workspace, ct);
            _read[workspace] = (policy, now);
            return policy;
        }
        catch (Exception exception) when (known && exception is not OperationCanceledException)
        {
            return kept.Policy;
        }
    }
}
