using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Npgsql;
using Prism.Agents.Diagnostics;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Testing;
using Prism.Gateway;

namespace Prism.Agents.DurabilityTests;

/// <summary>The perf tier's collection: its classes run alone, since they read process-wide numbers (threads, the runtime's meter).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerfCollection
{
    public const string Name = "Perf";
}

/// <summary>WP-9.1 (NFR-PERF-3; design 13, section 9; adds to WP-1.8's <c>ConcurrentRunsTests</c>): one process holds 1,000 runs that wait on a
/// model answering after ten seconds, with the in-process host and the in-memory stores. Every run completes, and the process does not hold a
/// thread per run: the thread pool stays far below the number of runs. The thread count is reported, and judged against the processor count only
/// on the reference deployment (<c>PRISM_AGENTS_REFERENCE_DEPLOYMENT=1</c>).</summary>
[Trait("Category", "Perf")]
[Collection(PerfCollection.Name)]
public sealed class ConcurrentRunsTests(ITestOutputHelper output)
{
    private const int Runs = 1000;

    [Fact]
    public async Task A_thousand_runs_waiting_on_the_model_complete_without_a_thread_per_run()
    {
        var ct = TestContext.Current.CancellationToken;
        var model = new SlowModel(TimeSpan.FromSeconds(10));
        await using var host = await AgentTestHost.Create().StartingAt(DateTimeOffset.UtcNow)
            .WithModels(p =>
            {
                p.AddChatModel("slow");
                p.SetChatClient("slow", model, ModelCapabilities.Streaming);
            })
            .WithAgent("waiter", a => a.WithInstructions("You wait for the model.").UseModel("scripted/slow"))
            .WithComposition(agents => agents.UseTimeProvider(TimeProvider.System))
            .BuildAsync(ct);
        var baseline = ThreadPool.ThreadCount;
        var peakThreads = 0;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                peakThreads = Math.Max(peakThreads, ThreadPool.ThreadCount);
                await Task.Delay(100, CancellationToken.None);
            }
        }, CancellationToken.None);

        var watch = Stopwatch.StartNew();
        var handles = await Task.WhenAll(Enumerable.Range(0, Runs).Select(i =>
            host.Runner.StartAsync(new RunRequest { Agent = "waiter", Input = [new ChatMessage(ChatRole.User, $"wait {i}")] }, ct).AsTask()));
        var waiting = model.Waiting;
        var results = await Task.WhenAll(handles.Select(h => h.WaitAsync(ct).AsTask()));
        var elapsed = watch.Elapsed;
        await sampling.CancelAsync();
        await sampler;

        output.WriteLine($"local, not the reference deployment: {Runs} runs, {model.PeakWaiting} waiting on the model at once ({waiting} when the last start returned), " +
            $"all ended in {elapsed.TotalSeconds:F1} s; thread pool {baseline} before, peak {peakThreads}; {Environment.ProcessorCount} processors; " +
            $"process threads {Process.GetCurrentProcess().Threads.Count}");
        results.Should().OnlyContain(r => r.Status == RunStatus.Completed, "every run completes");
        model.PeakWaiting.Should().BeGreaterThan(Runs / 2, "the runs wait on the model together, not one after another");
        peakThreads.Should().BeLessThan(Runs / 4, "a run waiting on I/O holds no thread");
        if (Environment.GetEnvironmentVariable("PRISM_AGENTS_REFERENCE_DEPLOYMENT") == "1")
        {
            peakThreads.Should().BeLessThanOrEqualTo(Environment.ProcessorCount * 4, "NFR-PERF-3: the thread count stays near the processor count");
        }
    }

    /// <summary>A model that answers after a delay, and counts the calls waiting on it.</summary>
    private sealed class SlowModel(TimeSpan delay) : IChatClient
    {
        private int _waiting;
        private int _peak;

        public int Waiting => Volatile.Read(ref _waiting);

        public int PeakWaiting => Volatile.Read(ref _peak);

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var now = Interlocked.Increment(ref _waiting);
            int seen;
            while ((seen = Volatile.Read(ref _peak)) < now && Interlocked.CompareExchange(ref _peak, now, seen) != seen)
            {
            }

            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Waited.")) { ModelId = "slow", FinishReason = ChatFinishReason.Stop };
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}

/// <summary>WP-9.1 (NFR-SCL-1, NFR-PERF-4; design 13, section 9; left open by WP-4.4): the load profile on the Prism AI Workflow host on PostgreSQL,
/// at a modest concurrency, with a starter that starts runs detached and one worker, then two: every run completes, the second worker takes a
/// share of the runs, and the throughput of each and the runtime's overhead of a step on PostgreSQL (<c>prism.agents.step.overhead</c>) are
/// reported. A third of the runs wait for an approval, decided as they park. The connections of the processes are released when they stop. The
/// numbers are judged against their budgets only on the reference deployment (<c>PRISM_AGENTS_REFERENCE_DEPLOYMENT=1</c>); on a workstation the
/// two workers share one machine with the database, so a second worker cannot show the reference deployment's gain.</summary>
[Trait("Category", "Perf")]
[Collection(PostgresCollection.Name)]
public sealed class TwoInstanceThroughputTests(PostgresServer server, ITestOutputHelper output)
{
    private const int RunsPerPhase = 60;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Runs_complete_on_one_worker_and_on_two_and_the_second_takes_a_share()
    {
        var alone = await PhaseAsync(workers: 1, sequential: true);
        var one = await PhaseAsync(workers: 1);
        var two = await PhaseAsync(workers: 2);

        output.WriteLine($"local, not the reference deployment (PostgreSQL in a container on this machine, {Environment.ProcessorCount} processors):");
        foreach (var (name, phase) in new[] { ("one run at a time", alone), ("one worker", one), ("two workers", two) })
        {
            output.WriteLine($"  {name}: {phase.Runs} runs in {phase.Elapsed.TotalSeconds:F1} s, {phase.Runs / phase.Elapsed.TotalSeconds:F1} runs/s; runs by worker " +
                $"{string.Join(", ", phase.ByWorker.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}"))}; step overhead on PostgreSQL p50 {Percentile(phase.Overhead, 0.5):F2} ms, " +
                $"p95 {Percentile(phase.Overhead, 0.95):F2} ms over {phase.Overhead.Count} steps (budget 30 ms); connections of the app login {phase.ConnectionsDuring} during, {phase.ConnectionsAfter} after");
        }

        output.WriteLine($"  Prism-Agents' store operations of one run at a time, per step ({alone.Overhead.Count} steps): " + string.Join(", ",
            alone.Store.OrderByDescending(p => p.Value.Milliseconds).Select(p => $"{p.Key} {(double)p.Value.Trips / Math.Max(1, alone.Overhead.Count):F2}x {p.Value.Milliseconds / Math.Max(1, alone.Overhead.Count):F2} ms")));
        two.ByWorker.Should().HaveCount(2, "NFR-SCL-1: any instance takes any run").And.OnlyContain(p => p.Value > 0);
        (one.ConnectionsAfter, two.ConnectionsAfter).Should().Be((0, 0), "a stopped process holds no connection");
        if (Environment.GetEnvironmentVariable("PRISM_AGENTS_REFERENCE_DEPLOYMENT") == "1")
        {
            Percentile(alone.Overhead, 0.95).Should().BeLessThanOrEqualTo(30, "NFR-PERF-4: at most 30 ms at the 95th percentile on PostgreSQL");
            two.Elapsed.Should().BeLessThan(one.Elapsed, "a second worker adds throughput");
        }
    }

    private async Task<Phase> PhaseAsync(int workers, bool sequential = false)
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var gateways = new List<IAsyncDisposable>();
        var backend = (PostgreSqlBackend)await server.NewBackendAsync();
        using var overhead = new OverheadListener();
        try
        {
            var compose = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
            Phase phase;
            await using (var rig = new DurableRig(backend))
            {
                var starter = await rig.StartAsync("starter", o =>
                {
                    compose(o);
                    o.Role = RunHostRole.Starter;
                });
                for (var i = 1; i <= workers; i++)
                {
                    await rig.StartAsync($"worker-{i}", compose);
                }

                overhead.Clear();
                var watch = Stopwatch.StartNew();
                async Task<RunId> StartAsync(int i) => (await starter.Get<IAgentRunner>().StartAsync(new RunRequest
                {
                    Agent = "support",
                    Input = [new ChatMessage(ChatRole.User, i % 3 == 0 ? ReferenceScenarios.Approval : ReferenceScenarios.TwoTools)],
                    User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
                    Mode = RunStartMode.Detached,
                }, Ct)).Id;
                var runs = new List<RunId>();
                if (sequential)
                {
                    // One run at a time: the overhead of a step with no other run in flight.
                    for (var i = 0; i < RunsPerPhase / 3; i++)
                    {
                        runs.Add(await StartAsync(i));
                        await EndedAsync(starter, runs[^1]);
                    }
                }
                else
                {
                    runs.AddRange(await Task.WhenAll(Enumerable.Range(0, RunsPerPhase).Select(StartAsync)));
                }

                var connections = await AppConnectionsAsync(backend);
                foreach (var run in runs)
                {
                    var record = await EndedAsync(starter, run);
                    record.Status.Should().Be(RunStatus.Completed, $"{record.Error?.Code}: {record.Error?.Message}");
                }

                var elapsed = watch.Elapsed;
                var byWorker = ledger.Effects.GroupBy(e => e.Process).ToDictionary(g => g.Key, g => g.Select(e => e.Run).Distinct().Count());
                phase = new Phase(runs.Count, elapsed, byWorker, overhead.Values, connections, 0) { Store = overhead.Store };
            }

            NpgsqlConnection.ClearAllPools();
            return phase with { ConnectionsAfter = await ConnectionsSettledAsync(backend) };
        }
        finally
        {
            foreach (var gateway in gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }

    // The run's end, approving each approval as it parks.
    private static async Task<RunRecord> EndedAsync(DurableProcess process, RunId run)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(120));
        while (true)
        {
            if (await process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, patience.Token) is { IsTerminal: true } record)
            {
                return record;
            }

            if (await process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, patience.Token) is { Pending.Count: > 0 } state)
            {
                foreach (var request in state.Pending)
                {
                    try
                    {
                        await process.Get<IRunControl>().DecideAsync(Callers.Of(ReferenceScenarios.Approver), run, request.RequestId,
                            ApprovalOutcome.Approve(ReferenceScenarios.Approver), patience.Token);
                    }
                    catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunAlreadyAnswered)
                    {
                    }
                }
            }

            await Task.Delay(50, patience.Token);
        }
    }

    // The connections of the app login once those just closed have gone: a server process leaves pg_stat_activity a moment after its client
    // closes the connection, so a count taken at once can see one that is already closed (the integration pass of 2026-12-24, third). Read again
    // for up to 10 seconds until none is left; a connection still held after that is counted.
    private static async Task<int> ConnectionsSettledAsync(PostgreSqlBackend backend)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (true)
        {
            var count = await AppConnectionsAsync(backend);
            if (count == 0 || DateTimeOffset.UtcNow >= deadline)
            {
                return count;
            }

            await Task.Delay(100, Ct);
        }
    }

    private static async Task<int> AppConnectionsAsync(PostgreSqlBackend backend)
    {
        var database = new NpgsqlConnectionStringBuilder(backend.OwnerConnectionString).Database;
        await using var connection = new NpgsqlConnection(backend.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = $1 AND usename = $2", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = database! });
        command.Parameters.Add(new NpgsqlParameter { Value = PostgresServer.AppLogin });
        return Convert.ToInt32(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static double Percentile(IReadOnlyList<double> values, double share)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        return sorted[(int)Math.Min(sorted.Count - 1, Math.Ceiling(sorted.Count * share) - 1)];
    }

    private sealed record Phase(int Runs, TimeSpan Elapsed, Dictionary<string, int> ByWorker, List<double> Overhead, int ConnectionsDuring, int ConnectionsAfter)
    {
        public IReadOnlyDictionary<string, (long Trips, double Milliseconds)> Store { get; init; } = new Dictionary<string, (long, double)>();
    }
}

/// <summary>Collects the runtime's <c>prism.agents.step.overhead</c> of every process of this test process.</summary>
internal sealed class OverheadListener : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<double> _values = new();
    private readonly ConcurrentDictionary<string, long> _trips = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, double> _storeTime = new(StringComparer.Ordinal);

    public OverheadListener()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if ((instrument.Meter.Name == PrismAgentsTelemetry.Name && instrument.Name == PrismAgentsTelemetryNames.Metrics.StepOverhead)
                || instrument.Meter.Name == PostgreSqlStores.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (instrument.Meter.Name == PostgreSqlStores.MeterName)
            {
                _storeTime.AddOrUpdate((string)tags[0].Value!, value, (_, sum) => sum + value);
            }
            else
            {
                _values.Enqueue(value);
            }
        });
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => _trips.AddOrUpdate((string)tags[0].Value!, value, (_, sum) => sum + value));
        _listener.Start();
    }

    public List<double> Values => [.. _values];

    /// <summary>Prism-Agents' round trips and store time by operation, since the last <see cref="Clear"/>.</summary>
    public IReadOnlyDictionary<string, (long Trips, double Milliseconds)> Store =>
        _trips.ToDictionary(p => p.Key, p => (p.Value, _storeTime.GetValueOrDefault(p.Key)), StringComparer.Ordinal);

    public void Clear()
    {
        _values.Clear();
        _trips.Clear();
        _storeTime.Clear();
    }

    public void Dispose() => _listener.Dispose();
}
