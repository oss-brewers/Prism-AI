using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Prism.Studio.E2E.Tests.Deployment;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>The Standard profile for the performance suite, started once for its tests.</summary>
public sealed class PerformanceDeployment : IAsyncLifetime
{
    private StandardDeployment? _deployment;

    internal StandardDeployment Deployment => _deployment ?? throw new InvalidOperationException("The deployment has not started.");

    public async ValueTask InitializeAsync() => _deployment = await StandardDeployment.StartAsync("pst-perf", TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_deployment is not null)
        {
            await _deployment.DisposeAsync();
        }
    }
}

/// <summary>T12.5, <c>PerformanceSuite</c> (requirements, section 9.1; design 09, section 5): the performance requirements against the Standard
/// profile with a simulated model, run by <c>./build.ps1 test-load</c> after <c>./build.ps1 images</c>. Each test writes its numbers as evidence
/// (<see cref="RequirementEvidence"/>). STU-PERF-1 is the browser's (<c>CanvasScaleJourney</c>, which the target runs too); the in-process
/// benchmarks of T3.4, T5.5 and T6.5 (<c>OverheadBenchmark</c>, <c>ValidatorBenchmark</c>, <c>PublishLoadTests</c>) run with them. A budget that
/// the requirement sets for the reference environment (a mid-range server, not a developer's laptop running every container at once) is asserted
/// when <c>PRISM_STUDIO_REFERENCE_ENV=1</c>; elsewhere the suite asserts what does not depend on the machine and records the number.</summary>
[Trait("Category", "Load")]
public sealed class PerformanceSuite(PerformanceDeployment fixture) : IClassFixture<PerformanceDeployment>
{
    private const int Streams = 200;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Reference => Environment.GetEnvironmentVariable("PRISM_STUDIO_REFERENCE_ENV") == "1";

    private StandardDeployment Deployment => fixture.Deployment;

    private static double Percentile(List<double> values, double p)
    {
        values.Sort();
        return values.Count == 0 ? double.NaN : values[Math.Min(values.Count - 1, (int)Math.Ceiling(values.Count * p) - 1)];
    }

    [Fact]
    public async Task STU_PERF_2_a_draft_of_200_nodes_validates_within_300_ms_at_the_95th_percentile()
    {
        using var client = Deployment.Client();
        var design = await StandardDeployment.DesignAsync(client, "perf-validate", "intake", "flow", Ct);
        var hash = await StandardDeployment.SaveAsync(client, design, StandardDeployment.Flow(200, "A step"), Ct);
        var times = new List<double>();
        for (var i = 0; i < 65; i++)
        {
            var clock = Stopwatch.StartNew();
            var (status, body) = await StandardDeployment.SendAsync(client, HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash }, Ct);
            var elapsed = clock.Elapsed.TotalMilliseconds;
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            if (i >= 5)
            {
                times.Add(elapsed);
            }
        }

        var p50 = Percentile(times, 0.5);
        var p95 = Percentile(times, 0.95);
        RequirementEvidence.Write("STU-PERF-2", nameof(PerformanceSuite), new
        {
            profile = "standard",
            nodes = 200,
            measured = times.Count,
            p50Ms = Math.Round(p50, 1),
            p95Ms = Math.Round(p95, 1),
            budgetAsserted = Reference,
            what = "POST …/draft:validate through the load balancer, as the client measures it (network and the balancer included)",
        });
        TestContext.Current.TestOutputHelper?.WriteLine($"STU-PERF-2: p50 {p50:F1} ms, p95 {p95:F1} ms over {times.Count} validations of 200 nodes");
        if (Reference)
        {
            p95.Should().BeLessThan(300, "a draft of 200 nodes validates within 300 ms at the 95th percentile, measured from outside the deployment");
        }
    }

    [Fact]
    public async Task STU_PERF_3_a_design_is_published_within_5_seconds_at_the_95th_percentile()
    {
        using var client = Deployment.Client(timeout: TimeSpan.FromSeconds(120));
        var design = await StandardDeployment.DesignAsync(client, "perf-publish", "intake", "flow", Ct);
        var times = new List<double>();
        for (var round = 0; round < 20; round++)
        {
            var hash = await StandardDeployment.SaveAsync(client, design, StandardDeployment.Flow(200, $"Step of round {round}"), Ct);
            var clock = Stopwatch.StartNew();
            var (status, view) = await StandardDeployment.SendAsync(client, HttpMethod.Post, $"{design}:publish", new { draftHash = hash }, Ct);
            times.Add(clock.Elapsed.TotalMilliseconds);
            status.Should().Be(HttpStatusCode.Created, view.ToString());
        }

        var p50 = Percentile(times, 0.5);
        var p95 = Percentile(times, 0.95);
        RequirementEvidence.Write("STU-PERF-3", nameof(PerformanceSuite), new
        {
            profile = "standard",
            design = "a flow of 200 steps",
            measured = times.Count,
            p50Ms = Math.Round(p50),
            p95Ms = Math.Round(p95),
            budgetAsserted = Reference,
        });
        TestContext.Current.TestOutputHelper?.WriteLine($"STU-PERF-3: p50 {p50:F0} ms, p95 {p95:F0} ms over {times.Count} publications");
        if (Reference)
        {
            p95.Should().BeLessThan(5000);
        }
    }

    [Fact]
    public async Task STU_PERF_5_a_streamed_token_reaches_the_client_without_being_buffered()
    {
        using var client = Deployment.Client(DeploymentJourney.AppKey);
        await StreamAsync(client, "warm", Ct);
        var gaps = new List<double>();
        var byToken = Enumerable.Range(0, StandardDeployment.Tokens).Select(_ => new List<double>()).ToArray();
        var unbuffered = 0;
        for (var i = 0; i < 5; i++)
        {
            var stream = await StreamAsync(client, $"single{i}", Ct);
            stream.Error.Should().BeNull();
            gaps.AddRange(stream.Gaps);
            unbuffered += Unbuffered(stream, StandardDeployment.TokenDelay) ? 1 : 0;
            for (var n = 0; n < stream.Gaps.Count; n++)
            {
                byToken[n].Add(stream.Gaps[n]);
            }
        }

        var p50 = Percentile(gaps, 0.5);
        var p95 = Percentile(gaps, 0.95);
        RequirementEvidence.Write("STU-PERF-5", nameof(PerformanceSuite), new
        {
            profile = "standard",
            tokens = gaps.Count,
            tokenIntervalMs = StandardDeployment.TokenDelay.TotalMilliseconds,
            gapP50Ms = Math.Round(p50, 1),
            gapP95Ms = Math.Round(p95, 1),
            gapMaxByTokenMs = byToken.Select(g => Math.Round(g.DefaultIfEmpty(double.NaN).Max(), 1)).ToList(),
            streamsReadAsSpreadAsWritten = unbuffered,
            budgetAsserted = Reference,
            what = "from the simulated model writing a token to the client reading it through Studio, the runtime and the load balancer",
        });
        TestContext.Current.TestOutputHelper?.WriteLine($"STU-PERF-5: a token's gap from the model to the client p50 {p50:F1} ms, p95 {p95:F1} ms over {gaps.Count} tokens");
        gaps.Should().HaveCount(5 * StandardDeployment.Tokens, "every token reached the client");
        unbuffered.Should().Be(5, "each stream's tokens reached the client spread as the model wrote them: nothing held them back to send together");
        if (Reference)
        {
            p95.Should().BeLessThan(StandardDeployment.TokenDelay.TotalMilliseconds,
                "each token reaches the client before the model writes the next: nothing between them holds tokens back");
        }
    }

    [Fact]
    public async Task STU_PERF_4_and_6_two_hundred_streams_at_once_with_studios_overhead_and_one_read_of_an_artefact_per_process()
    {
        using var client = Deployment.Client(DeploymentJourney.AppKey, TimeSpan.FromSeconds(180));

        // Warm each instance, then count the reads of published artefacts from here on (STU-PERF-6): PostgreSQL's own statistics of the table.
        for (var i = 0; i < 8; i++)
        {
            (await StreamAsync(client, $"warm{i}", Ct)).Error.Should().BeNull();
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        var readsBefore = await ArtefactScansAsync();
        var began = DateTimeOffset.UtcNow;
        // Two hundred people at once: forty callers, five streams each (Studio admits 30 requests a minute and 8 open streams of one caller),
        // started over two seconds, each answer three seconds long, so that all two hundred are open together; the client counts the most open.
        var callers = StandardDeployment.LoadKeys.Select(k => Deployment.Client(k, TimeSpan.FromSeconds(180))).ToList();
        Stream[] streams;
        try
        {
            var started = new List<Task<Stream>>();
            for (var i = 0; i < Streams; i++)
            {
                started.Add(StreamAsync(callers[i % callers.Count], $"load{i}", Ct, StandardDeployment.LoadTokens));
                await Task.Delay(10, Ct);
            }

            streams = await Task.WhenAll(started);
        }
        finally
        {
            callers.ForEach(c => c.Dispose());
        }

        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        var readsAfter = await ArtefactScansAsync();

        streams.Where(s => s.Error is not null).Select(s => s.Error).Should().BeEmpty("each of the {0} streams completes", Streams);
        var firstTokens = streams.Select(s => s.FirstTokenMs).ToList();
        var unbuffered = streams.Count(s => Unbuffered(s, StandardDeployment.LoadTokenDelay));

        // Studio's own time before the component is called (the instrument prism.studio.app.overhead.duration): from the start of studio.app.run
        // to the start of its call start_run, from the spans the studio instances wrote.
        var spans = await Deployment.SpansAsync(Ct, "studio");
        var calls = spans.Where(s => s.Name == "studio.plane.call" && s.Attributes.GetValueOrDefault("prism.studio.operation") == "start_run")
            .GroupBy(s => s.Parent).ToDictionary(g => g.Key, g => g.Min(s => s.Start));
        var overheads = spans.Where(s => s.Name == "studio.app.run" && s.Start >= began && calls.ContainsKey(s.Id))
            .Select(s => (calls[s.Id] - s.Start).TotalMilliseconds).ToList();

        var overheadP50 = Percentile(overheads, 0.5);
        var overheadP95 = Percentile(overheads, 0.95);
        var firstP95 = Percentile(firstTokens, 0.95);
        RequirementEvidence.Write("STU-PERF-4", nameof(PerformanceSuite), new
        {
            profile = "standard",
            streams = Streams,
            mostOpenAtOnce = _peak,
            runsMeasured = overheads.Count,
            overheadP50Ms = Math.Round(overheadP50, 1),
            overheadP95Ms = Math.Round(overheadP95, 1),
            firstTokenP50Ms = Math.Round(Percentile(firstTokens, 0.5)),
            firstTokenP95Ms = Math.Round(firstP95),
            streamsReadAsSpreadAsWritten = unbuffered,
            budgetAsserted = Reference,
            what = "Studio's time from studio.app.run to its call start_run (the instrument prism.studio.app.overhead.duration), from the studio instances' spans; and, for context, the client's time to its first token",
        });
        RequirementEvidence.Write("STU-PERF-6", nameof(PerformanceSuite), new
        {
            profile = "standard",
            runs = Streams,
            versions = 1,
            runtimeAndStudioProcesses = 4,
            readsOfPublishedArtefacts = readsAfter - readsBefore,
            what = "PostgreSQL's scans of prism_studio.published_artefacts while 200 runs of one version ran, after each instance had run it once",
        });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"STU-PERF-4: Studio's overhead p50 {overheadP50:F1} ms, p95 {overheadP95:F1} ms over {overheads.Count} runs of {Streams} at once; first token p95 {firstP95:F0} ms; " +
            $"STU-PERF-6: {readsAfter - readsBefore} read(s) of published artefacts");

        overheads.Count.Should().BeGreaterThanOrEqualTo(Streams, "every run's spans are in the studio instances' logs");
        unbuffered.Should().Be(Streams, "under load too, each stream's tokens reach the client spread as the model wrote them (STU-PERF-5)");
        (readsAfter - readsBefore).Should().Be(0, "each process read the version once, before the load: no run of the two hundred read it again (STU-PERF-6)");
        if (Reference)
        {
            _peak.Should().BeGreaterThanOrEqualTo(Streams * 9 / 10, "the streams were open together");
            overheadP95.Should().BeLessThan(50, "an app adds at most 50 ms at the 95th percentile before the first token");
        }
    }

    private async Task<long> ArtefactScansAsync() =>
        long.Parse(await Deployment.Project.SqlAsync(
            "SELECT coalesce(seq_scan, 0) + coalesce(idx_scan, 0) FROM pg_stat_all_tables WHERE schemaname = 'prism_studio' AND relname = 'published_artefacts'", Ct),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One streamed run of the chat app: when its first token reached the client, and each token's gap from the model writing it.</summary>
    private sealed record Stream(string? Error, double FirstTokenMs, IReadOnlyList<double> Gaps);

    /// <summary>Whether a stream was passed on as it was written: over its second half, its tokens reached the client spread out at least half as
    /// far as the model wrote them. Tokens held back and sent together arrive at once whatever their spacing; tokens late under load arrive late
    /// but still spaced. The first half is left out: a client's stream may catch up with its run's at the start.</summary>
    private static bool Unbuffered(Stream stream, TimeSpan pause)
    {
        var count = stream.Gaps.Count;
        var half = count / 2;
        var written = (count - 1 - half) * pause.TotalMilliseconds;
        var read = written + stream.Gaps[count - 1] - stream.Gaps[half];
        return count > 2 && read >= written / 2;
    }

    private int _open;
    private int _peak;

    private async Task<Stream> StreamAsync(HttpClient client, string request, CancellationToken ct, int tokens = StandardDeployment.Tokens)
    {
        var sent = Stopwatch.GetTimestamp();
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/workspaces/{StandardDeployment.Workspace}/apps/chat/runs", UriKind.Relative))
            {
                Content = JsonContent.Create(new { input = new { text = request } }),
            };
            message.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new Stream($"{request}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}", double.NaN, []);
            }

            var open = Interlocked.Increment(ref _open);
            InterlockedMax(ref _peak, open);
            try
            {
                return await ReadAsync(response, request, sent, tokens, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            return new Stream($"{request}: {exception.GetType().Name} {exception.Message}", double.NaN, []);
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private async Task<Stream> ReadAsync(HttpResponseMessage response, string request, long sent, int tokens, CancellationToken ct)
    {
        var model = Deployment.Model;
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(body);
        var received = new Dictionary<int, long>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(150));
        while (received.Count < tokens && await reader.ReadLineAsync(stop.Token) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var now = Stopwatch.GetTimestamp();
            for (var n = 0; n < tokens; n++)
            {
                if (!received.ContainsKey(n) && line.Contains(StandardDeployment.Token(request, n), StringComparison.Ordinal))
                {
                    received[n] = now;
                }
            }
        }

        if (received.Count < tokens)
        {
            return new Stream($"{request}: {received.Count} of {tokens} tokens", double.NaN, []);
        }

        var gaps = new List<double>();
        foreach (var (n, at) in received.OrderBy(r => r.Key))
        {
            gaps.Add(Stopwatch.GetElapsedTime(model.Emitted[StandardDeployment.Token(request, n)], at).TotalMilliseconds);
        }

        return new Stream(null, Stopwatch.GetElapsedTime(sent, received[0]).TotalMilliseconds, gaps);
    }
}
