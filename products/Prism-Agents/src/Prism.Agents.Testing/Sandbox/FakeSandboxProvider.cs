using System.Collections.Concurrent;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Testing.Sandbox;

/// <summary>A sandbox provider for tests that runs no code (design 13, section 3): its sandboxes interpret <see cref="FakeSandboxProvider.Language"/>,
/// a script of one directive a line, in memory. It keeps a session's sandbox when it declares <see cref="SandboxCapabilities.Sessions"/>, applies
/// the wall-clock and output limits of its spec, and reports the isolation level it is told to, so that a test can make a provider whose
/// probe is below a minimum, or one whose descriptor claims more than its probe. It passes <c>TCK-SANDBOX</c>'s contract cases.</summary>
/// <remarks>The directives: <c>print TEXT</c> and <c>error TEXT</c> write a line to the output or the error stream; <c>exit N</c> ends with
/// the exit code; <c>input NAME</c> prints an input's JSON; <c>return JSON</c> sets the result, and <c>return-input NAME</c> sets it to an input; <c>write NAME TEXT</c> writes a file;
/// <c>read NAME</c> prints a file; <c>flood N</c> writes N characters to the output; <c>sleep</c> waits until it is stopped; <c>whoami</c> prints
/// the user id of a container's programs; <c>env</c> prints the names of a sandbox's fixed environment; <c>connect</c> prints <c>refused</c>;
/// <c>fork N</c>, <c>fill N</c> and <c>burn</c> reach the process, disk and processor-time limits when N is above them (WP-6.9), and <c>alloc N</c>
/// the memory limit when N bytes are above it (WP-9.5, G-6). A session's
/// sandbox idle past its spec's idle limit is destroyed with its files at the next acquisition.</remarks>
public sealed class FakeSandboxProvider : ISandboxProvider
{
    /// <summary>The language of the fake's scripts.</summary>
    public const string Language = "fake-script";

    private readonly ConcurrentDictionary<(TenantId Tenant, SessionId Session), FakeSandbox> _kept = new();
    private readonly ConcurrentQueue<SandboxSpec> _acquired = new();
    private readonly TimeProvider _time;
    private int _probes;
    private int _sequence;

    /// <summary>Creates the provider.</summary>
    /// <param name="isolation">The level its probe finds, and that each sandbox reports unless <see cref="EstablishedIsolation"/> says otherwise.</param>
    /// <param name="id">Its id.</param>
    /// <param name="capabilities">What it declares.</param>
    /// <param name="time">The clock of its time limits; the system's when null.</param>
    public FakeSandboxProvider(SandboxIsolation isolation = SandboxIsolation.UserSpaceKernel, string id = "fake",
        SandboxCapabilities capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.NetworkAllowList,
        TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ProbedIsolation = isolation;
        Descriptor = new SandboxProviderDescriptor { Id = id, Languages = [Language], Capabilities = capabilities };
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public SandboxProviderDescriptor Descriptor { get; set; }

    /// <summary>The level the probe finds.</summary>
    public SandboxIsolation ProbedIsolation { get; set; }

    /// <summary>The level each new sandbox reports; <see cref="ProbedIsolation"/> when null.</summary>
    public SandboxIsolation? EstablishedIsolation { get; set; }

    /// <summary>When set, the probe throws it, as a provider whose engine cannot be reached does.</summary>
    public Exception? ProbeFailure { get; set; }

    /// <summary>What <see cref="CheckHealthAsync"/> reports.</summary>
    public SandboxHealth Health { get; set; } = SandboxHealth.Ok;

    /// <summary>How many times the probe ran.</summary>
    public int ProbeCount => _probes;

    /// <summary>The specs of every acquisition, in order.</summary>
    public IReadOnlyList<SandboxSpec> Acquired => [.. _acquired];

    /// <inheritdoc />
    public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _probes);
        return ProbeFailure is { } failure ? ValueTask.FromException<SandboxIsolation>(failure) : ValueTask.FromResult(ProbedIsolation);
    }

    /// <inheritdoc />
    public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ct.ThrowIfCancellationRequested();
        if (!Descriptor.Runs(spec.Language))
        {
            throw new PermanentPortException($"The fake sandbox runs '{Language}', not '{spec.Language}'.");
        }

        var level = EstablishedIsolation ?? ProbedIsolation;
        if (!level.Satisfies(spec.MinimumIsolation))
        {
            throw new PermanentPortException($"The fake sandbox gives {level}, below the minimum {spec.MinimumIsolation}.");
        }

        if (!spec.Network.IsClosed && !Descriptor.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowList))
        {
            throw new CapabilityNotSupportedException(nameof(SandboxCapabilities.NetworkAllowList));
        }

        _acquired.Enqueue(spec);
        var key = (spec.Tenant, spec.Session);
        if (Descriptor.Capabilities.HasFlag(SandboxCapabilities.Sessions) && _kept.TryGetValue(key, out var kept) && !kept.Destroyed)
        {
            if (kept.ReleasedAt is { } released && _time.GetUtcNow() - released >= kept.IdleLimit)
            {
                kept.Destroyed = true;
                _kept.TryRemove(key, out _);
            }
            else
            {
                kept.IsNew = false;
                kept.ReleasedAt = null;
                return ValueTask.FromResult<ISandbox>(kept);
            }
        }

        var sandbox = new FakeSandbox($"{Descriptor.Id}-{Interlocked.Increment(ref _sequence)}", level, spec, _time, Release);
        if (Descriptor.Capabilities.HasFlag(SandboxCapabilities.Sessions))
        {
            _kept[key] = sandbox;
        }

        return ValueTask.FromResult<ISandbox>(sandbox);
    }

    /// <inheritdoc />
    public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(Health);

    /// <inheritdoc />
    public ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        if (_kept.TryRemove((tenant, session), out var kept))
        {
            kept.Destroyed = true;
            return ValueTask.FromResult(true);
        }

        return ValueTask.FromResult(false);
    }

    // A session's sandbox is kept; any other is destroyed with its files.
    private void Release(FakeSandbox sandbox)
    {
        if (!Descriptor.Capabilities.HasFlag(SandboxCapabilities.Sessions))
        {
            sandbox.Destroyed = true;
        }
        else
        {
            sandbox.ReleasedAt = _time.GetUtcNow();
        }
    }
}
