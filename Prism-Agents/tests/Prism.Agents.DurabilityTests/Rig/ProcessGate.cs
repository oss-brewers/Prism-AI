using System.Reflection;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>Whether a host process of a rig is alive. A process is killed in two moves, as a process that the operating system stops would be:
/// it dies at once (<see cref="Die"/>), after which nothing it does reaches a store, a model, a tool or a caller; and it is then torn down
/// (<see cref="TearDown"/>), which releases the calls it froze in, each with a <see cref="ProcessKilledException"/>.</summary>
public sealed class ProcessGate(string process)
{
    private readonly CancellationTokenSource _torn = new();
    private volatile bool _dead;

    public string Process { get; } = process;

    public bool IsDead => _dead;

    /// <summary>The process dies: from now on every call it makes through the gate fails, and writes nothing.</summary>
    public void Die() => _dead = true;

    /// <summary>The process is torn down: the calls frozen in <see cref="FreezeAsync"/> end.</summary>
    public void TearDown()
    {
        _dead = true;
        _torn.Cancel();
    }

    /// <summary>Throws when the process is dead.</summary>
    public void ThrowIfDead()
    {
        if (_dead)
        {
            throw new ProcessKilledException(Process);
        }
    }

    /// <summary>The call that killed the process does nothing more: it waits until the process is torn down, then fails.</summary>
    public async Task FreezeAsync()
    {
        try
        {
            await Task.Delay(Timeout.Infinite, _torn.Token);
        }
        catch (OperationCanceledException)
        {
        }

        throw new ProcessKilledException(Process);
    }
}

/// <summary>What a call made by a process that was killed fails with.</summary>
public sealed class ProcessKilledException(string process) : Exception($"The process '{process}' was killed.");

/// <summary>A decorator of any interface whose every call goes through a <see cref="ProcessGate"/>: while the process lives it is the inner
/// object's; once the process is dead it fails, so that nothing a dead process does reaches the shared store.</summary>
public class GatedProxy : DispatchProxy
{
    private object _inner = null!;
    private ProcessGate _gate = null!;

    /// <summary>The decorator of <paramref name="inner"/> under <paramref name="gate"/>.</summary>
    public static T Create<T>(T inner, ProcessGate gate)
        where T : class
    {
        var proxy = Create<T, GatedProxy>();
        var gated = (GatedProxy)(object)proxy;
        gated._inner = inner;
        gated._gate = gate;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        _gate.ThrowIfDead();
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}
