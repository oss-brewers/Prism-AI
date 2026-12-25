using System.Diagnostics;
using System.Text.Json;
using Prism.Studio.Apps.Running;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>T3.4, STU-PERF-4: Studio's own time from a run request to the component's call, on a warm instance. It is recorded with the time of a
/// bare transaction on the same database, since the transactions before the call are most of it. Its median, counted in bare transactions, must stay within half
/// as much again as the recorded baseline in <c>tests/fixtures/benchmarks/stu-perf-4.json</c>, and its tail within three times; the 50 ms at the 95th percentile is held on the reference environment
/// (<c>PRISM_STUDIO_REFERENCE_ENV=1</c>, T12.5), not on a developer's container.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Load")]
public sealed class OverheadBenchmark(PostgreSqlFixture postgres)
{
    private const int Warm = 30;
    private const int Measured = 200;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task Studios_time_before_the_component_is_called_is_within_its_budget()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RunnerRig.CreateAsync(postgres, follow: true);
        var app = await rig.LiveAppAsync();
        long called = 0;
        rig.Agents.Called = permission =>
        {
            if (permission == "runs.start")
            {
                called = Stopwatch.GetTimestamp();
            }
        };

        var times = new List<double>(Measured);
        for (var i = 0; i < Warm + Measured; i++)
        {
            var from = Stopwatch.GetTimestamp();
            (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), ct)).IsSuccess.Should().BeTrue();
            if (i >= Warm)
            {
                times.Add(Stopwatch.GetElapsedTime(from, called).TotalMilliseconds);
            }
        }

        var bare = new List<double>(Measured);
        for (var i = 0; i < Measured; i++)
        {
            var from = Stopwatch.GetTimestamp();
            await using (var tx = await rig.Source.BeginForAsync(app.Workspace, ct))
            {
                await using var command = tx.Command("SELECT 1");
                await command.ExecuteScalarAsync(ct);
                await tx.CommitAsync(ct);
            }

            bare.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        }

        var (p50, p95) = Percentiles(times);
        var (bare50, bare95) = Percentiles(bare);
        var result = new
        {
            requirement = "STU-PERF-4",
            measured = Measured,
            p50Ms = Math.Round(p50, 2),
            p95Ms = Math.Round(p95, 2),
            bareTransactionP50Ms = Math.Round(bare50, 2),
            bareTransactionP95Ms = Math.Round(bare95, 2),
            at = DateTimeOffset.UtcNow,
        };
        var output = Path.Combine(AppContext.BaseDirectory, "benchmarks");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "stu-perf-4.json"), JsonSerializer.Serialize(result), ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"STU-PERF-4: p50 {p50:F2} ms, p95 {p95:F2} ms over {Measured} warm runs; a bare transaction p50 {bare50:F2} ms.");

        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_REFERENCE_ENV") == "1")
        {
            p95.Should().BeLessThan(Budget.TotalMilliseconds);
        }

        using var baseline = JsonDocument.Parse(await File.ReadAllTextAsync(Baseline(), ct));
        var recorded = baseline.RootElement;
        var ratio = recorded.GetProperty("p50Ms").GetDouble() / recorded.GetProperty("bareTransactionP50Ms").GetDouble();
        (p50 / bare50).Should().BeLessThan(ratio * 1.5, "Studio's time before the call, counted in bare transactions on the same database, is a regression past half as much again");
        p95.Should().BeLessThan((recorded.GetProperty("p95Ms").GetDouble() * 3) + 2, "a tail of more than three times the baseline is a finding");
    }

    private static (double P50, double P95) Percentiles(List<double> values)
    {
        values.Sort();
        return (values[values.Count / 2], values[(int)(values.Count * 0.95)]);
    }

    private static string Baseline()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "tests", "fixtures", "benchmarks", "stu-perf-4.json");
    }
}
