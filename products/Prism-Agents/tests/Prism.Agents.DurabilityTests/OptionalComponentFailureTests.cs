using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;

namespace Prism.Agents.DurabilityTests;

/// <summary>Makes each optional component of a run fail in turn (plan 05, WP-4.13; design 13, section 10, "Optional component fails"; NFR-REL-2):
/// a lifecycle handler that throws or hangs, the event stream's consumer that fails or walks away, the telemetry exporter that throws, and a
/// store write that is slow. The knowledge connection is phase 5's and the audit sink is not optional on this host (STATUS.md, section 4).</summary>
public sealed class OptionalComponentHarness
{
    /// <summary>A lifecycle handler that throws on every delivery.</summary>
    public static IRunLifecycleHandler ThrowingHandler { get; } = new Throwing();

    /// <summary>A lifecycle handler that never returns until it is cancelled.</summary>
    public static IRunLifecycleHandler HangingHandler { get; } = new Hanging();

    /// <summary>The log records of the processes of a case.</summary>
    public RecordingLogs Logs { get; } = new();

    /// <summary>Composes the failing component into each process of a case.</summary>
    public Action<DurableProcessOptions> With(IRunLifecycleHandler? handler = null) => o =>
    {
        o.Logs = Logs;
        var services = o.Services;
        o.Services = (s, gate) =>
        {
            services?.Invoke(s, gate);
            if (handler is not null)
            {
                s.AddSingleton(handler);
            }
        };
    };

    private sealed class Throwing : IRunLifecycleHandler
    {
        public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct) => throw new InvalidOperationException("The lifecycle handler is broken.");
    }

    private sealed class Hanging : IRunLifecycleHandler
    {
        public async ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct) => await Task.Delay(Timeout.Infinite, ct);
    }
}

/// <summary>Each optional component failing in turn: the run completes and the failure is reported; a required component failing stops the run
/// cleanly (NFR-REL-2). On the in-memory stores, with two processes.</summary>
[Trait("Category", "Durability")]
public sealed class OptionalComponentFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_lifecycle_handler_that_throws_does_not_stop_the_run_and_its_failure_is_reported()
    {
        var harness = new OptionalComponentHarness();

        var outcome = await ScenarioRunner.RunAsync(new InMemoryBackend(), ReferenceScenarios.OneTool, new FaultPlan(), Ct, harness.With(OptionalComponentHarness.ThrowingHandler));

        (outcome.Root.Status, outcome.Root.Output).Should().Be((RunStatus.Completed, "Order 42 has shipped."));
        harness.Logs.Records.Should().Contain(r => r.Level >= LogLevel.Warning && r.Message.Contains("lifecycle handler", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_lifecycle_handler_that_hangs_does_not_stop_the_run()
    {
        var harness = new OptionalComponentHarness();

        var outcome = await ScenarioRunner.RunAsync(new InMemoryBackend(), ReferenceScenarios.OneTool, new FaultPlan(), Ct, harness.With(OptionalComponentHarness.HangingHandler));

        (outcome.Root.Status, outcome.Root.Output).Should().Be((RunStatus.Completed, "Order 42 has shipped."));
    }

    [Fact]
    public async Task A_consumer_of_the_event_stream_that_fails_or_walks_away_does_not_stop_the_run()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(new InMemoryBackend());
        var stepper = new Conformance.Hosting.ScriptedRunStepper();
        var process = await rig.StartAsync("a", host.Process(stepper));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = await ScriptedHost.StartAsync(process, stepper, Ct, Conformance.Hosting.ScriptedAdvance.Continue(), Conformance.Hosting.ScriptedAdvance.Hold(release),
            Conformance.Hosting.ScriptedAdvance.Continue(), Conformance.Hosting.ScriptedAdvance.Finish());

        // One consumer throws from inside its loop; another takes one event and never reads again, nor disposes its enumerator.
        var failing = async () =>
        {
            await foreach (var e in process.Host.ReadEventsAsync(ScriptedHost.Tenant, run, 0, follow: true, Ct))
            {
                throw new InvalidOperationException($"The consumer broke on event {e.Sequence}.");
            }
        };
        await failing.Should().ThrowAsync<InvalidOperationException>();
        var abandoned = process.Host.ReadEventsAsync(ScriptedHost.Tenant, run, 0, follow: true, Ct).GetAsyncEnumerator(Ct);
        (await abandoned.MoveNextAsync()).Should().BeTrue();
        release.SetResult();

        (await ScriptedHost.EndedAsync(process.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 1, 2, 3);
        GC.KeepAlive(abandoned);
    }

    [Fact]
    public async Task A_store_write_that_is_slow_does_not_stop_the_run()
    {
        var outcome = await ScenarioRunner.RunAsync(new InMemoryBackend(), ReferenceScenarios.OneTool,
            new FaultPlan { At = "T4 root step 0 c1", Kind = FaultKind.Delay, Delay = TimeSpan.FromSeconds(3) }, Ct);

        (outcome.Root.Status, outcome.Root.Output).Should().Be((RunStatus.Completed, "Order 42 has shipped."));
        outcome.Effects.Should().ContainSingle("the lease outlives a slow write, and no other process takes the step");
    }

    [Fact]
    public async Task A_required_component_that_fails_stops_the_run_cleanly()
    {
        var harness = new OptionalComponentHarness();

        // The journal (required) refuses the step's commit, every time.
        var outcome = await ScenarioRunner.RunAsync(new InMemoryBackend(), ReferenceScenarios.OneTool, new FaultPlan { At = "T5 root step 0", Kind = FaultKind.Fail }, Ct,
            harness.With());

        (outcome.Root.Status, outcome.Root.EndReason, outcome.Root.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted));
        outcome.Root.StepCount.Should().Be(0, "no step was committed");
        outcome.Points.Should().NotContain("T5 root step 0");
        outcome.Effects.Should().ContainSingle("the result of the call was recorded, and every attempt replays it rather than running it again");
        outcome.AuditIntact.Should().BeTrue();
    }
}

/// <summary>The telemetry exporter throwing (NFR-REL-2): OpenTelemetry's SDK exports the spans of the run through an exporter that throws on every
/// batch, synchronously as each span ends. A tracer provider listens process-wide, so this class runs alone. (A raw <see cref="ActivityListener"/>
/// that throws when a span of the stepper ends is dropped by the stepper since the second integration pass of 2026-12-24:
/// <c>TraceShapeTests.A_listener_that_throws_as_the_steppers_spans_end_fails_neither_the_step_nor_the_run</c>.)</summary>
[Trait("Category", "Durability")]
[Collection(TelemetryCollection.Name)]
public sealed class TelemetryExportFailureTests
{
    [Fact]
    public async Task A_telemetry_exporter_that_throws_does_not_stop_the_run()
    {
        var exporter = new ThrowingExporter();
        using (OpenTelemetry.Sdk.CreateTracerProviderBuilder().AddSource(Diagnostics.PrismAgentsTelemetry.Name)
            .AddProcessor(new OpenTelemetry.SimpleActivityExportProcessor(exporter)).Build())
        {
            var outcome = await ScenarioRunner.RunAsync(new InMemoryBackend(), ReferenceScenarios.OneTool, new FaultPlan(), TestContext.Current.CancellationToken);

            (outcome.Root.Status, outcome.Root.Output).Should().Be((RunStatus.Completed, "Order 42 has shipped."));
        }

        exporter.Calls.Should().BePositive("the run's spans reached the exporter, which threw");
    }

    private sealed class ThrowingExporter : OpenTelemetry.BaseExporter<Activity>
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public override OpenTelemetry.ExportResult Export(in OpenTelemetry.Batch<Activity> batch)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The exporter is broken.");
        }
    }
}

/// <summary>The classes that touch process-wide telemetry, run apart from every other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryCollection
{
    public const string Name = "Process-wide telemetry";
}

/// <summary>The log records of the processes of a case.</summary>
public sealed class RecordingLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<(LogLevel Level, string Category, string Message)> _records = new();

    public IReadOnlyList<(LogLevel Level, string Category, string Message)> Records => [.. _records];

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(RecordingLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner._records.Enqueue((logLevel, category, formatter(state, exception)));
    }
}
