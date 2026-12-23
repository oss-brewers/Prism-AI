using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Prism.Agents.Sandbox;

/// <summary>What each provider's runtime really gives, measured once per provider and process (design 10, section 2; SBX-3). The level is the
/// probe's, never the level the provider's configuration names: a provider whose descriptor claims more than its probe confirms is reported at
/// the probed level, with a warning. A probe that fails is not kept, so the next check probes again; a level the port does not define is
/// <see cref="SandboxIsolation.None"/>.</summary>
internal sealed class SandboxIsolationProbe(ILoggerFactory? loggers = null)
{
    private readonly ConcurrentDictionary<ISandboxProvider, Lazy<Task<SandboxIsolation>>> _levels = new(ReferenceEqualityComparer.Instance);
    private readonly ILogger _logger = (ILogger?)loggers?.CreateLogger<SandboxIsolationProbe>() ?? NullLogger.Instance;

    public async ValueTask<SandboxIsolation> GetAsync(ISandboxProvider provider, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var probe = _levels.GetOrAdd(provider, p => new Lazy<Task<SandboxIsolation>>(() => ProbeAsync(p), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return await probe.Value.WaitAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _levels.TryRemove(new KeyValuePair<ISandboxProvider, Lazy<Task<SandboxIsolation>>>(provider, probe));
            throw;
        }
    }

    // The probe belongs to every caller that waits for it, so no one caller's cancellation stops it.
    private async Task<SandboxIsolation> ProbeAsync(ISandboxProvider provider)
    {
        var level = await provider.ProbeIsolationAsync(CancellationToken.None);
        if (!Enum.IsDefined(level))
        {
            level = SandboxIsolation.None;
        }

        if (provider.Descriptor.ConfiguredIsolation is { } configured && !level.Satisfies(configured))
        {
            _logger.LogWarning("The sandbox provider {Provider} is configured for {Configured}, and its probe found {Probed}; it is reported at {Probed}.",
                provider.Descriptor.Id, configured, level, level);
        }

        return level;
    }
}
