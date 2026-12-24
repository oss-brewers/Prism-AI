using BenchmarkDotNet.Attributes;
using Prism.Agents.Events;
using Prism.Agents.Runs;

namespace Prism.Agents.Benchmarks;

/// <summary>The time of one step in process with the in-memory stores, a model that answers at once and a tool that returns at once
/// (NFR-PERF-1): a run of <see cref="BenchAgent.ToolSteps"/> tool steps and an answer, divided by its steps. For regressions against a stored
/// report; the percentile of NFR-PERF-1 is the budget run's (<see cref="BudgetRun"/>), read from the runtime's own instrument.</summary>
[MemoryDiagnoser]
public class StepOverheadBenchmark
{
    private BenchAgent _agent = null!;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _agent = await BenchAgent.StartAsync();
        await _agent.Runner.RunAsync(BenchAgent.Request(), CancellationToken.None);
    }

    [Benchmark(OperationsPerInvoke = BenchAgent.ToolSteps + 1)]
    public async Task<RunResult> StepAsync()
    {
        return await _agent.Runner.RunAsync(BenchAgent.Request(), CancellationToken.None);
    }

    [GlobalCleanup]
    public Task CleanupAsync() => _agent.DisposeAsync().AsTask();
}

/// <summary>A streamed answer of <see cref="BenchAgent.Deltas"/> updates, read to its end by the caller (NFR-PERF-2), divided by its updates. For
/// regressions; the delay of each update at its percentile is the budget run's.</summary>
[MemoryDiagnoser]
public class StreamingLatencyBenchmark
{
    private BenchAgent _agent = null!;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _agent = await BenchAgent.StartAsync();
        await DeltaAsync();
    }

    [Benchmark(OperationsPerInvoke = BenchAgent.Deltas)]
    public async Task<int> DeltaAsync()
    {
        var deltas = 0;
        await foreach (var e in _agent.Runner.RunStreamingAsync(BenchAgent.Request(BenchAgent.Stream), CancellationToken.None))
        {
            deltas += e is ContentDeltaEvent ? 1 : 0;
        }

        return deltas;
    }

    [GlobalCleanup]
    public Task CleanupAsync() => _agent.DisposeAsync().AsTask();
}
