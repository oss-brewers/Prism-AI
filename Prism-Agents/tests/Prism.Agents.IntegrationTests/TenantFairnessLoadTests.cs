using System.Diagnostics;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.4 (NFR-SCL-3; design 13, section 9): one tenant at its quota on concurrent runs does not raise another tenant's admission latency
/// beyond the budget of 10% at the 95th percentile. Tenant A's starters keep it at its limit (refused starts, and runs that end and free their
/// slot), while tenant B admits and ends runs; B's latency is compared with B alone. Measured against the container of this run, which is not the
/// reference deployment: a perf test, run apart, that reports its numbers and judges them only where <c>PRISM_AGENTS_REFERENCE_DEPLOYMENT=1</c>.
/// That no start of B is refused, and that A never exceeds its limit, is judged everywhere.</summary>
[Trait("Category", "Perf")]
public sealed class TenantFairnessLoadTests(PostgresFixture db, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_tenant_at_saturation_does_not_raise_another_tenants_admission_latency()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var a = new TenantId("tenant-a");
        var b = new TenantId("tenant-b");

        var alone = await AdmitAsync(stores, b, 200);

        using var saturate = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var admittedA = 0;
        var peakA = 0;
        var starters = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!saturate.IsCancellationRequested)
            {
                var admission = await stores.Runs.CreateAsync(a, Run(5), CancellationToken.None);
                if (admission.Outcome == RunAdmissionOutcome.Created)
                {
                    Interlocked.Increment(ref admittedA);
                    InterlockedMax(ref peakA, admission.ActiveRuns);
                    await stores.Runs.ProjectAsync(a, admission.Run!.Id, End(), CancellationToken.None);
                }
            }
        }, CancellationToken.None)).ToList();
        await Task.Delay(200, Ct);
        var contended = await AdmitAsync(stores, b, 200);
        await saturate.CancelAsync();
        await Task.WhenAll(starters);

        var (p95Alone, p95Contended) = (Percentile(alone, 0.95), Percentile(contended, 0.95));
        output.WriteLine($"PostgreSQL {db.ServerVersion}: tenant B's admission p95 {p95Alone:F2} ms alone, {p95Contended:F2} ms beside tenant A at its quota " +
            $"({(p95Contended / p95Alone - 1) * 100:F0}%; budget 10%); tenant A admitted {admittedA}, peak {peakA} of 5");
        peakA.Should().BeLessThanOrEqualTo(5, "tenant A never exceeds its limit");
        admittedA.Should().BeGreaterThan(0);
        if (Environment.GetEnvironmentVariable("PRISM_AGENTS_REFERENCE_DEPLOYMENT") == "1")
        {
            p95Contended.Should().BeLessThanOrEqualTo(p95Alone * 1.10, "NFR-SCL-3: at most 10% more at the 95th percentile");
        }
    }

    // B's admissions, each at a limit of 5 with no run of B in flight: every one is admitted, and the run ends at once.
    private static async Task<List<double>> AdmitAsync(Stores.PostgreSql.PostgreSqlStores stores, TenantId tenant, int count)
    {
        var times = new List<double>();
        for (var i = 0; i < count + 20; i++)
        {
            var started = Stopwatch.GetTimestamp();
            var admission = await stores.Runs.CreateAsync(tenant, Run(5), Ct);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            admission.Outcome.Should().Be(RunAdmissionOutcome.Created, "tenant B has room, whatever tenant A does");
            await stores.Runs.ProjectAsync(tenant, admission.Run!.Id, End(), Ct);
            if (i >= 20)
            {
                times.Add(elapsed);
            }
        }

        return times;
    }

    private static NewRun Run(int limit)
    {
        var at = DateTimeOffset.UtcNow;
        return new NewRun
        {
            Id = RunId.New(TimeProvider.System),
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            ConcurrentRunLimit = limit,
            CreatedAt = at,
        };
    }

    private static RunProjection End() => new() { Status = RunStatus.Completed, Sequence = 1, At = DateTimeOffset.UtcNow };

    private static double Percentile(List<double> values, double share)
    {
        var sorted = values.Order().ToList();
        return sorted[(int)Math.Min(sorted.Count - 1, sorted.Count * share)];
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
