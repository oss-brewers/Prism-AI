using System.Diagnostics;
using System.Net;
using System.Text;

namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// NFR-AVAIL-004 under load (WP-9.9): while requests and answer streams go on through both API replicas, each replica in
/// turn is taken out of the balancer's pool, stopped with its grace period, started again and put back, as a rolling
/// upgrade replaces a replica. No request may fail. An answer is stored nowhere, so a stream that is cut is not resumed
/// but asked again: a cut stream must have been cut cleanly, and the same question asked of the next replica must stream
/// to its end.
/// The replicas run the same image here: replacing them with the next release, and the migration step before, is
/// WP-9.12's upgrade test.
/// </summary>
[Trait("Category", "Chaos")]
[Collection(ChaosComposeDeployment.Name)]
public sealed class RollingUpgradeUnderLoadTests(ChaosComposeFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replicas_replaced_one_at_a_time_under_load__fail_no_request__and_a_cut_answer_streams_again_elsewhere()
    {
        var dataset = (await fixture.JsonAsync(HttpMethod.Post, "rag/v1/datasets", new { name = $"rolling {Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}" })).GetProperty("id").GetString()!;
        var (status, document) = await fixture.UploadAsync(fixture.ApiAddresses[0], dataset, "rolling.txt", ChaosComposeFixture.Text("redshank", 8));
        status.Should().Be(HttpStatusCode.Created);
        await fixture.IngestedAsync(dataset, [document!], TimeSpan.FromMinutes(3));

        var pool = new List<Uri>(fixture.ApiAddresses);
        var failures = new List<string>();
        var requests = 0;
        var streams = 0;
        var cut = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        Uri Next(int turn)
        {
            lock (pool)
            {
                return pool[turn % pool.Count];
            }
        }

        var traffic = Enumerable.Range(0, 4).Select(worker => Task.Run(async () =>
        {
            for (var turn = worker; !stop.IsCancellationRequested; turn++)
            {
                var path = (turn % 3) switch { 0 => "rag/v1/datasets?limit=10", 1 => $"rag/v1/datasets/{dataset}/documents?limit=10", _ => $"rag/v1/datasets/{dataset}" };
                using var client = fixture.Clients.CreateClient();
                using var request = fixture.Request(HttpMethod.Get, Next(turn), path);
                try
                {
                    using var response = await client.SendAsync(request, stop.Token);
                    Interlocked.Increment(ref requests);
                    if (!response.IsSuccessStatusCode)
                    {
                        lock (failures)
                        {
                            failures.Add($"{(int)response.StatusCode} {path}");
                        }
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested)
                {
                    lock (failures)
                    {
                        failures.Add($"{exception.GetType().Name} {request.RequestUri}");
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
            }
        })).Concat(Enumerable.Range(0, 2).Select(worker => Task.Run(async () =>
        {
            for (var turn = worker; !stop.IsCancellationRequested; turn++)
            {
                var (completed, _) = await StreamAsync(Next(turn), dataset, stop.Token);
                Interlocked.Increment(ref streams);
                if (!completed && !stop.IsCancellationRequested)
                {
                    // The client asks again, of the next replica in the pool.
                    Interlocked.Increment(ref cut);
                    var (again, _) = await StreamAsync(Next(turn + 1), dataset, stop.Token);
                    if (!again && !stop.IsCancellationRequested)
                    {
                        lock (failures)
                        {
                            failures.Add("a cut answer, asked again of the next replica, did not stream to its end");
                        }
                    }
                }
            }
        }))).ToList();

        var restarts = new List<TimeSpan>();
        foreach (var (service, replica) in new[] { ("api", fixture.ApiAddresses[0]), ("api-2", fixture.ApiAddresses[1]) })
        {
            await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
            lock (pool)
            {
                pool.Remove(replica);
            }

            // The balancer stops sending to the replica before it is stopped, as an orchestrator takes a terminating pod
            // out of its service's endpoints.
            await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
            var clock = Stopwatch.StartNew();
            await fixture.OnContainerAsync("restart", service, 1, "--time", "30");
            restarts.Add(clock.Elapsed);
            await fixture.HealthyAsync(service, 1, TimeSpan.FromMinutes(2));
            lock (pool)
            {
                pool.Add(replica);
            }
        }

        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        await stop.CancelAsync();
        await Task.WhenAll(traffic);

        TestContext.Current.TestOutputHelper?.WriteLine($"Requests {requests}, streams {streams} of which cut {cut}, restarts {string.Join(", ", restarts.Select(time => $"{time.TotalSeconds:0.0} s"))}");
        requests.Should().BePositive();
        streams.Should().BePositive();
        failures.Should().BeEmpty("a rolling replacement fails no request (NFR-AVAIL-004)");
        restarts.Should().AllSatisfy(time => time.Should().BeLessThan(TimeSpan.FromSeconds(60), "each replica stops within its grace and starts again"));
    }

    // A streamed answer from the dataset: whether it completed, and the id of its last event.
    private async Task<(bool Completed, long LastId)> StreamAsync(Uri replica, string dataset, CancellationToken cancellationToken)
    {
        using var client = fixture.Clients.CreateClient();
        using var request = fixture.Request(HttpMethod.Post, replica, "rag/v1/answers", new { question = "What does the redshank survey record?", datasets = new[] { dataset }, stream = true });
        long lastId = 0;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (false, 0);
            }

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken), Encoding.UTF8);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (line.StartsWith("id: ", StringComparison.Ordinal))
                {
                    lastId = long.Parse(line[4..], System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (line == "event: answer.completed")
                {
                    return (true, lastId);
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            // Cut: the client asks again.
        }

        return (false, lastId);
    }
}
