using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Resilience;

namespace PrismRag.Infrastructure.Tests.Resilience;

/// <summary>A primary handler that answers from a script and counts the requests that reach it.</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public ScriptedHandler Status(HttpStatusCode status, Action<HttpResponseMessage>? configure = null)
    {
        _answers.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
            configure?.Invoke(response);
            return Task.FromResult(response);
        });
        return this;
    }

    public ScriptedHandler Answer(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return _answers.TryDequeue(out var answer) ? answer(cancellationToken) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}

/// <summary>A body that gives its first chunk, then fails as a dropped connection does.</summary>
internal sealed class BreakingStream() : MemoryStream(Encoding.UTF8.GetBytes("data: first\n\n"))
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await base.ReadAsync(buffer, cancellationToken);
        return read > 0 ? read : throw new IOException("The connection dropped.");
    }
}

[Trait("Category", "Component")]
public sealed class ProviderResilienceTests : IDisposable
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new();
    private readonly ScriptedHandler _provider = new();

    private static readonly ProviderInstance _instance = new() { Id = "instance-a", ProviderId = "acme", Endpoint = new Uri("https://models.example.com") };

    private (IProviderHttpClientFactory Clients, ProviderHealthTracker Health, ServiceProvider Services) Build(Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Models:Http:RetryDelay"] = "00:00:00",
            ["Prism:Rag:Models:Http:MinimumThroughput"] = "2",
            ["Prism:Rag:Models:Http:FailureRatio"] = "0.5",
            ["Prism:Rag:Models:Http:SamplingDuration"] = "00:00:10",
            ["Prism:Rag:Models:Http:BreakDuration"] = "00:00:05",
        }.Concat(settings ?? []).GroupBy(pair => pair.Key).Select(group => group.Last())).Build();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddProviderResilience(configuration);
        services.AddHttpClient(ProviderHttpClients.ClientName).ConfigurePrimaryHttpMessageHandler(() => _provider);
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IProviderHttpClientFactory>(), provider.GetRequiredService<ProviderHealthTracker>(), provider);
    }

    private static Task<HttpResponseMessage> GetAsync(IProviderHttpClientFactory clients, ProviderInstance? instance = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var client = clients.CreateClient(instance ?? _instance);
        return client.GetAsync(new Uri("https://models.example.com/v1/models"), completion, Cancellation);
    }

    // A wait of the pipeline may start just after the time moves, so the time moves in steps until the work is done.
    private async Task AdvanceUntilAsync(Task task, TimeSpan step)
    {
        for (var steps = 0; !task.IsCompleted && steps < 200; steps++)
        {
            _time.Advance(step);
            await Task.Delay(5, Cancellation);
        }
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public async Task A_503_then_a_200__succeeds_after_a_retry()
    {
        _provider.Status(HttpStatusCode.ServiceUnavailable).Status(HttpStatusCode.OK);
        var (clients, _, services) = Build();
        using var _ = services;

        using var response = await GetAsync(clients);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _provider.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_429_with_retry_after__waits_the_time_it_asks_for()
    {
        _provider.Status(HttpStatusCode.TooManyRequests, response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2))).Status(HttpStatusCode.OK);
        var (clients, _, services) = Build();
        using var _ = services;

        var call = GetAsync(clients);
        await Task.Delay(50, Cancellation);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50, Cancellation);
        call.IsCompleted.Should().BeFalse("the provider asked for two seconds");
        await AdvanceUntilAsync(call, TimeSpan.FromSeconds(1));

        using var response = await call;
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _provider.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_stream_that_breaks_after_its_first_chunk__is_not_retried()
    {
        _provider.Answer(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BreakingStream()) })).Status(HttpStatusCode.OK);
        var (clients, _, services) = Build();
        using var _ = services;

        using var response = await GetAsync(clients, completion: HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync(Cancellation);
        var reading = async () =>
        {
            var buffer = new byte[64];
            while (await body.ReadAsync(buffer, Cancellation) > 0)
            {
            }
        };

        await reading.Should().ThrowAsync<IOException>();
        _provider.Calls.Should().Be(1, "the answer had begun, so the call is not made again");
    }

    [Fact]
    public async Task The_breaker__opens_after_its_threshold_short_circuits__and_a_half_open_probe_that_succeeds_closes_it()
    {
        _provider.Status(HttpStatusCode.InternalServerError).Status(HttpStatusCode.InternalServerError).Status(HttpStatusCode.OK);
        var (clients, health, services) = Build(new() { ["Prism:Rag:Models:Http:MaxRetries"] = "0" });
        using var _ = services;

        (await GetAsync(clients)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await GetAsync(clients)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var refused = () => GetAsync(clients);

        await refused.Should().ThrowAsync<TransientPortException>();
        _provider.Calls.Should().Be(2, "an open circuit does not reach the provider");
        health.StateOf(_instance.Id).Should().Be(ProviderCircuitState.Open);
        (await new ProviderHealthCheck(health).CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Degraded);

        _time.Advance(TimeSpan.FromSeconds(6));
        using var probe = await GetAsync(clients);

        probe.StatusCode.Should().Be(HttpStatusCode.OK);
        health.StateOf(_instance.Id).Should().Be(ProviderCircuitState.Closed);
        (await new ProviderHealthCheck(health).CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        health.All.Should().ContainSingle().Which.Instance.Should().Be(_instance.Id);
    }

    [Fact]
    public async Task Each_instance__has_its_own_breaker()
    {
        _provider.Status(HttpStatusCode.InternalServerError).Status(HttpStatusCode.InternalServerError).Status(HttpStatusCode.OK);
        var (clients, health, services) = Build(new() { ["Prism:Rag:Models:Http:MaxRetries"] = "0" });
        using var _ = services;

        (await GetAsync(clients)).Dispose();
        (await GetAsync(clients)).Dispose();
        using var other = await GetAsync(clients, _instance with { Id = "instance-b" });

        other.StatusCode.Should().Be(HttpStatusCode.OK);
        health.StateOf("instance-b").Should().Be(ProviderCircuitState.Closed);
    }

    [Fact]
    public async Task Beyond_the_concurrency_limit__calls_queue__and_beyond_the_queue_they_are_refused()
    {
        var release = new TaskCompletionSource();
        _provider.Answer(async _ =>
        {
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }).Status(HttpStatusCode.OK);
        var (clients, _, services) = Build(new() { ["Prism:Rag:Models:Http:MaxConcurrency"] = "1", ["Prism:Rag:Models:Http:QueueLimit"] = "1" });
        using var _ = services;

        var first = GetAsync(clients);
        await Task.Delay(50, Cancellation);
        var queued = GetAsync(clients);
        await Task.Delay(50, Cancellation);
        var refused = () => GetAsync(clients);

        await refused.Should().ThrowAsync<ThrottledPortException>();
        queued.IsCompleted.Should().BeFalse("it waits for the call in flight");
        release.SetResult();
        (await first).StatusCode.Should().Be(HttpStatusCode.OK);
        (await queued).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_total_timeout__is_enforced()
    {
        _provider.Answer(async cancellationToken =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var (clients, _, services) = Build(new() { ["Prism:Rag:Models:Http:TotalTimeout"] = "00:00:03", ["Prism:Rag:Models:Http:AttemptTimeout"] = "00:00:03", ["Prism:Rag:Models:Http:MaxRetries"] = "0" });
        using var _ = services;

        var call = GetAsync(clients);
        await AdvanceUntilAsync(call, TimeSpan.FromSeconds(1));

        await ((Func<Task>)(() => call)).Should().ThrowAsync<TimeoutPortException>();
    }

    [Fact]
    public void Options_out_of_range__stop_the_host()
    {
        var failed = new ProviderHttpOptionsValidator().Validate(null, new ProviderHttpOptions { TotalTimeout = TimeSpan.Zero, MaxRetries = 11, FailureRatio = 2, MaxConcurrency = 0 });

        failed.Failed.Should().BeTrue();
        failed.Failures.Should().HaveCount(4);
        new ProviderHttpOptionsValidator().Validate(null, new ProviderHttpOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void An_untagged_request__takes_the_untagged_pipeline() =>
        ProviderHttpClients.InstanceOf(new HttpRequestMessage()).Should().Be("untagged");
}

[Trait("Category", "Unit")]
public sealed class SsrfGuardHandlerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("2130706433")]
    public void Loopback_private_link_local_metadata_and_their_other_forms__are_private(string address) =>
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeTrue();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void A_public_address__is_allowed(string address)
    {
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeFalse();
        new SsrfGuard(new ProviderHttpOptions()).Allows("models.example.com", IPAddress.Parse(address)).Should().BeTrue();
    }

    [Fact]
    public void The_allow_list_and_the_switch__let_private_hosts_through()
    {
        var listed = new ProviderHttpOptions();
        listed.AllowedHosts.Add("ollama");

        new SsrfGuard(listed).Allows("OLLAMA", IPAddress.Parse("10.0.0.5")).Should().BeTrue();
        new SsrfGuard(listed).Allows("other", IPAddress.Parse("10.0.0.5")).Should().BeFalse();
        new SsrfGuard(new ProviderHttpOptions { AllowPrivateNetworks = true }).Allows("any", IPAddress.Loopback).Should().BeTrue();
    }

    [Fact]
    public async Task A_request_to_a_private_address__is_refused_before_it_connects()
    {
        using var server = new OneShotServer(HttpStatusCode.OK);
        using var handler = new SsrfGuard(new ProviderHttpOptions()).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        server.Accepted.Should().Be(0);
    }

    [Fact]
    public async Task An_allowed_host__is_reached__and_a_redirect_from_it_to_a_private_address_is_refused()
    {
        using var target = new OneShotServer(HttpStatusCode.OK);
        using var redirecting = new OneShotServer(HttpStatusCode.Redirect, $"http://localhost:{target.Port}/");
        var options = new ProviderHttpOptions();
        options.AllowedHosts.Add("127.0.0.1");
        using var handler = new SsrfGuard(options).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{redirecting.Port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        redirecting.Accepted.Should().Be(1, "the allowed host was reached");
        target.Accepted.Should().Be(0, "the redirect to a private address was refused");
    }

    [Fact]
    public async Task A_host_whose_allowed_addresses_all_refuse__fails_with_the_connection_error()
    {
        int port;
        using (var closed = new OneShotServer(HttpStatusCode.OK))
        {
            port = closed.Port;
        }

        var options = new ProviderHttpOptions();
        options.AllowedHosts.Add("localhost");
        using var handler = new SsrfGuard(options).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://localhost:{port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<SocketException>();
    }

    /// <summary>A loopback server that answers each connection with one status, and counts the connections.</summary>
    private sealed class OneShotServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _accepted;

        public OneShotServer(HttpStatusCode status, string? location = null)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _accepted);
                    var stream = connection.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token)))
                    {
                    }

                    var head = $"HTTP/1.1 {(int)status} Scripted\r\nContent-Length: 0\r\nConnection: close\r\n{(location is null ? string.Empty : $"Location: {location}\r\n")}\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Accepted => Volatile.Read(ref _accepted);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _listener.Dispose();
            _stop.Dispose();
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ProviderHealthTrackerTests
{
    [Fact]
    public async Task State_changes__surface__and_a_degraded_provider_never_fails_readiness()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
        using var tracker = new ProviderHealthTracker(time);

        tracker.StateOf("i").Should().Be(ProviderCircuitState.Closed);
        tracker.Report("i", ProviderCircuitState.Open);
        time.Advance(TimeSpan.FromSeconds(30));
        tracker.Report("i", ProviderCircuitState.HalfOpen);
        var check = await new ProviderHealthCheck(tracker).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        tracker.All.Should().ContainSingle().Which.Should().Be(new ProviderHealth("i", ProviderCircuitState.HalfOpen, time.GetUtcNow()));
        check.Status.Should().Be(HealthStatus.Degraded, "a provider that is down degrades the host, it never takes it out of service");
        check.Description.Should().Contain("i");
        var registration = new ServiceCollection().AddProviderResilience(new ConfigurationBuilder().Build()).BuildServiceProvider()
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Single(item => item.Name == ProviderHealthCheck.Name);
        registration.FailureStatus.Should().Be(HealthStatus.Degraded);
        registration.Tags.Should().NotContain("ready");
    }
}
