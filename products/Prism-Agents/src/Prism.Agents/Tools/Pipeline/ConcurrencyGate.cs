using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The concurrency gate of a run (design 06, section 4.4; design 04, section 9.3): a semaphore of <c>RunLimits.MaxParallelToolCalls</c>
/// slots that every executing call of the run passes. A call of a tool that is <see cref="ToolDescriptor.IsParallelSafe"/> takes one slot; any
/// other takes every slot, so that it runs alone. The gates of one container are kept by run while a call holds one, and dropped when the
/// last call leaves. The gate is the run's, a child run's too: a delegation holds a slot of its caller's gate while its child runs, so a child
/// that took its root's gate would wait for ever behind a caller that allows one call at a time (WP-7.2; STATUS.md, section 4).</summary>
internal sealed class ConcurrencyGate : IDisposable
{
    private static readonly ConditionalWeakTable<object, Registry> Registries = [];
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _whole = new(1, 1);

    private ConcurrencyGate(int slots)
    {
        Slots = slots;
        _slots = new SemaphoreSlim(slots, slots);
    }

    /// <summary>The slots of the gate.</summary>
    public int Slots { get; }

    /// <summary>The slots that are free.</summary>
    public int Free => _slots.CurrentCount;

    /// <summary>Enters the gate of a run, and holds it until the lease is disposed.</summary>
    /// <param name="services">A provider of the container whose gates are used.</param>
    /// <param name="run">The run.</param>
    /// <param name="slots">The run's <c>MaxParallelToolCalls</c>; at least one slot is kept.</param>
    /// <param name="alone">Whether the call takes every slot: a tool that is not parallel-safe.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>The lease.</returns>
    public static ValueTask<Lease> EnterAsync(IServiceProvider services, RunId run, int slots, bool alone, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        var key = (object?)services.GetService<IServiceScopeFactory>() ?? services;
        return Registries.GetValue(key, _ => new Registry()).EnterAsync(run, Math.Max(1, slots), alone, ct);
    }

    /// <summary>The gate a run holds now, where a call holds one; for a test.</summary>
    /// <param name="services">A provider of the container.</param>
    /// <param name="run">The run.</param>
    /// <returns>The gate, or null.</returns>
    internal static ConcurrencyGate? Current(IServiceProvider services, RunId run)
    {
        var key = (object?)services.GetService<IServiceScopeFactory>() ?? services;
        return Registries.TryGetValue(key, out var registry) ? registry.Find(run) : null;
    }

    /// <summary>Takes one slot, or every slot.</summary>
    /// <param name="alone">Whether every slot is taken.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>The slots taken.</returns>
    internal async ValueTask<int> TakeAsync(bool alone, CancellationToken ct)
    {
        if (!alone)
        {
            await _slots.WaitAsync(ct);
            return 1;
        }

        // One call at a time gathers every slot, so that two calls that run alone never each hold a part of the gate.
        await _whole.WaitAsync(ct);
        var taken = 0;
        try
        {
            for (; taken < Slots; taken++)
            {
                await _slots.WaitAsync(ct);
            }
        }
        catch
        {
            if (taken > 0)
            {
                _slots.Release(taken);
            }

            throw;
        }
        finally
        {
            _whole.Release();
        }

        return taken;
    }

    /// <summary>Gives back the slots taken.</summary>
    /// <param name="taken">The slots.</param>
    internal void Give(int taken) => _slots.Release(taken);

    /// <summary>Disposes of the semaphores, once no call holds or waits for the gate.</summary>
    public void Dispose()
    {
        _slots.Dispose();
        _whole.Dispose();
    }

    /// <summary>A call's hold of the gate.</summary>
    internal sealed class Lease(Registry registry, RunId run, ConcurrencyGate gate, int taken) : IAsyncDisposable
    {
        private int _disposed;

        public ConcurrencyGate Gate { get; } = gate;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Gate.Give(taken);
                registry.Leave(run);
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The gates of a container, by run, each with the calls that hold or wait for it.</summary>
    internal sealed class Registry
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<RunId, (ConcurrencyGate Gate, int Users)> _gates = [];

        public async ValueTask<Lease> EnterAsync(RunId run, int slots, bool alone, CancellationToken ct)
        {
            ConcurrencyGate gate;
            lock (_lock)
            {
                gate = _gates.TryGetValue(run, out var entry) ? entry.Gate : new ConcurrencyGate(slots);
                _gates[run] = (gate, entry.Users + 1);
            }

            try
            {
                return new Lease(this, run, gate, await gate.TakeAsync(alone, ct));
            }
            catch
            {
                Leave(run);
                throw;
            }
        }

        public ConcurrencyGate? Find(RunId run)
        {
            lock (_lock)
            {
                return _gates.TryGetValue(run, out var entry) ? entry.Gate : null;
            }
        }

        public void Leave(RunId run)
        {
            lock (_lock)
            {
                if (!_gates.TryGetValue(run, out var entry))
                {
                    return;
                }

                if (entry.Users <= 1)
                {
                    _gates.Remove(run);
                    entry.Gate.Dispose();
                }
                else
                {
                    _gates[run] = (entry.Gate, entry.Users - 1);
                }
            }
        }
    }
}
