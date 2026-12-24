using Prism.Agents.Hosting;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Hosting;

/// <summary>What a run host supplies to run <c>TCK-RUNHOST</c> (design 08, section 8): a host over the stepper the suite gives it, with stores of
/// its own in which the suite's runs are admitted. A durable host also starts a second instance over the same stores.</summary>
public interface IRunHostFixture
{
    /// <summary>Starts a host that advances runs with the stepper given.</summary>
    /// <param name="stepper">The suite's scripted stepper.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <returns>The host, and the way to admit runs in its stores.</returns>
    ValueTask<IRunHostUnderTest> StartAsync(IRunStepper stepper, CancellationToken ct);
}

/// <summary>A run host started by a fixture of <c>TCK-RUNHOST</c>.</summary>
public interface IRunHostUnderTest : IAsyncDisposable
{
    /// <summary>The host.</summary>
    IRunHost Host { get; }

    /// <summary>Creates a run as admission would, so that the host can start it.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the run exists.</returns>
    ValueTask AdmitAsync(TenantId tenant, RunId run, CancellationToken ct);

    /// <summary>A second instance of the host over the same stores, for a durable host; null for one that is not durable.</summary>
    /// <param name="stepper">The stepper of the second instance.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <returns>The second instance, or null.</returns>
    ValueTask<IRunHost?> StartSecondInstanceAsync(IRunStepper stepper, CancellationToken ct);

    /// <summary>The lifecycle handler the fixture registered with the host, for the lifecycle group; null skips the group (WP-4.3).</summary>
    RecordingLifecycleHandler? Lifecycle => null;
}
