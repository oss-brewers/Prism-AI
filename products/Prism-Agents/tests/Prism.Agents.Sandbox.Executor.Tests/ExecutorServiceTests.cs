using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Sandbox.Executor.Tests.ExecutorHost;

namespace Prism.Agents.Sandbox.Executor.Tests;

/// <summary>WP-6.6: the executor service (design 10, section 9; SBX-17), on the fake provider: an unauthenticated request creates nothing; the
/// sessions of two callers, and of two tenants of one caller, are apart; at capacity the answer is "busy" and nothing ran; a session is ended
/// with its files when its client goes away; readiness is false when the engine cannot be reached; it refuses to start outside Development
/// with no caller; its metrics count what it did.</summary>
[Trait("Category", "Component")]
public sealed class ExecutorServiceTests
{
    [Fact]
    public async Task An_unauthenticated_request_creates_nothing()
    {
        await using var host = await StartAsync();
        var session = new string('a', 64);
        foreach (var token in new[] { null, "wrong", TokenA + "x", TokenA[..^1] })
        {
            using var response = await SendAsync(host, HttpMethod.Post, "execute", Execute("write out.txt done", session), token);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            using var open = await SendAsync(host, HttpMethod.Post, $"sessions/{session}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, token);
            open.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        host.Provider.Acquired.Should().BeEmpty("nothing is created before the request is authenticated");
        host.Service.OpenSessions.Should().Be(0);
    }

    [Fact]
    public async Task The_sessions_of_two_callers_and_of_two_tenants_are_apart()
    {
        await using var host = await StartAsync();
        var shared = new string('b', 64);
        (await SendAsync(host, HttpMethod.Post, "execute", Execute("write out.txt of-a", shared), TokenA)).StatusCode.Should().Be(HttpStatusCode.OK);

        // The same session id with another caller's token is another session: it is not open, and opening it gives a new, empty sandbox.
        (await SendAsync(host, HttpMethod.Get, $"sessions/{shared}/files", null, TokenB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var opened = await ReadAsync(await SendAsync(host, HttpMethod.Post, $"sessions/{shared}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, TokenB));
        opened["isNew"]!.GetValue<bool>().Should().BeTrue();
        var listed = await ReadAsync(await SendAsync(host, HttpMethod.Get, $"sessions/{shared}/files", null, TokenB));
        listed["files"]!.AsArray().Should().BeEmpty();

        // Two tenants of one caller have two session ids, since the client derives each from the tenant and the session.
        var other = new string('c', 64);
        await SendAsync(host, HttpMethod.Post, $"sessions/{other}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, TokenA);
        (await ReadAsync(await SendAsync(host, HttpMethod.Get, $"sessions/{other}/files", null, TokenA)))["files"]!.AsArray().Should().BeEmpty();
        var specs = host.Provider.Acquired;
        specs.Select(s => (s.Tenant.Value, s.Session.Value)).Distinct().Should().HaveCount(3);
        specs.Where(s => s.Session.Value == shared).Select(s => s.Tenant.Value).Distinct().Should().BeEquivalentTo(["runtime-a", "runtime-b"],
            "the caller's name is the tenant the provider keeps the sandbox for");
    }

    [Fact]
    public async Task At_capacity_the_answer_is_busy_and_nothing_ran()
    {
        await using var host = await StartAsync(settings: s =>
        {
            s["Prism:Agents:Sandbox:Executor:MaxConcurrentSandboxes"] = "1";
            s["Prism:Agents:Sandbox:Executor:MaxQueue"] = "0";
            s["Prism:Agents:Sandbox:Executor:RetryAfter"] = "00:00:03";
        });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = SendAsync(host, HttpMethod.Post, "execute", Execute("sleep"), TokenA, cancel.Token);
        await WaitUntilAsync(() => host.Provider.Acquired.Count == 1);

        using var busy = await SendAsync(host, HttpMethod.Post, "execute", Execute("print never"), TokenB);
        busy.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        busy.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(3));
        (await ReadAsync(busy))["code"]!.GetValue<string>().Should().Be("busy");
        host.Provider.Acquired.Should().HaveCount(1, "the refused request created no sandbox and ran nothing");

        await cancel.CancelAsync();
        await FluentActions.Awaiting(() => running).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task When_the_provider_holds_its_most_sandboxes_for_the_caller_the_answer_is_busy_with_the_providers_wait()
    {
        // WP-9.4, R-13: the container provider refuses a sandbox beyond its room as throttled, before anything is made; the executor says busy.
        await using var host = await StartAsync();
        host.Provider.AcquireFailure = new ThrottledPortException("The container provider holds its most sandboxes for the tenant 'runtime-a'.", TimeSpan.FromSeconds(7));

        using var busy = await SendAsync(host, HttpMethod.Post, "execute", Execute("print never", session: "kept-1"), TokenA);
        busy.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        busy.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(7));
        var answer = await ReadAsync(busy);
        answer["code"]!.GetValue<string>().Should().Be("busy");
        answer["error"]!.GetValue<string>().Should().Contain("most sandboxes");

        host.Provider.AcquireFailure = null;
        using var after = await SendAsync(host, HttpMethod.Post, "execute", Execute("print ran", session: "kept-1"), TokenA);
        after.StatusCode.Should().Be(HttpStatusCode.OK, "a sandbox given back makes room again");
    }

    [Fact]
    public async Task A_session_whose_client_went_away_is_ended_with_its_files_at_its_idle_limit()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-24T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        await using var host = await StartAsync(time: time);
        var session = new string('d', 64);
        var message = Execute("write out.txt kept", session);
        message["session"]!["idleSeconds"] = 60;
        (await SendAsync(host, HttpMethod.Post, "execute", message, TokenA)).StatusCode.Should().Be(HttpStatusCode.OK);

        time.Advance(TimeSpan.FromSeconds(59));
        (await host.Service.SweepAsync(Ct)).Should().Be(0, "the session is within its idle limit");
        time.Advance(TimeSpan.FromSeconds(2));
        (await host.Service.SweepAsync(Ct)).Should().Be(1);
        host.Provider.Ended.Should().ContainSingle(e => e.Session.Value == session && e.Tenant.Value == "runtime-a");
        (await SendAsync(host, HttpMethod.Get, $"sessions/{session}/files", null, TokenA)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var reopened = await ReadAsync(await SendAsync(host, HttpMethod.Post, $"sessions/{session}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, TokenA));
        reopened["isNew"]!.GetValue<bool>().Should().BeTrue("the sandbox went with its files");
    }

    [Fact]
    public async Task A_sandbox_of_one_execution_is_ended_when_its_client_goes_away()
    {
        await using var host = await StartAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = SendAsync(host, HttpMethod.Post, "execute", Execute("sleep"), TokenA, cancel.Token);
        await WaitUntilAsync(() => host.Provider.Acquired.Count == 1);
        await cancel.CancelAsync();
        await FluentActions.Awaiting(() => running).Should().ThrowAsync<OperationCanceledException>();
        await WaitUntilAsync(() => host.Provider.Ended.Count == 1);
        host.Provider.Ended.Single().Session.Should().Be(host.Provider.Acquired.Single().Session);
        host.Service.OpenSessions.Should().Be(0);
    }

    [Fact]
    public async Task Readiness_is_false_when_the_engine_cannot_be_reached_and_liveness_stays_true()
    {
        var fake = Fake();
        await using var host = await StartAsync(fake);
        (await host.Client.GetAsync(new Uri("healthz/ready", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        fake.Health = new SandboxHealth(false, "The container engine cannot be reached.");
        using var ready = await host.Client.GetAsync(new Uri("healthz/ready", UriKind.Relative), Ct);
        ready.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ReadAsync(ready))["ready"]!.GetValue<bool>().Should().BeFalse();
        (await host.Client.GetAsync(new Uri("healthz/live", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(host, HttpMethod.Get, "health", null, TokenA)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task It_refuses_to_start_outside_Development_with_no_caller_and_serves_anyone_in_Development()
    {
        static void NoCallers(Dictionary<string, string?> s)
        {
            foreach (var key in s.Keys.Where(k => k.Contains(":Callers:", StringComparison.Ordinal)).ToList())
            {
                s.Remove(key);
            }
        }

        var start = async () => await (await StartAsync(settings: NoCallers)).DisposeAsync();
        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("Callers");

        await using var development = await StartAsync(settings: NoCallers, environment: "Development");
        (await SendAsync(development, HttpMethod.Post, "execute", Execute("print hello"), token: null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_caller_with_a_short_token_or_a_name_that_is_not_one_is_refused_at_start()
    {
        var start = async () => await (await StartAsync(settings: s =>
        {
            s["Prism:Agents:Sandbox:Executor:Callers:0:Token"] = "short";
            s["Prism:Agents:Sandbox:Executor:Callers:1:Name"] = "has space";
        })).DisposeAsync();
        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Message.Should().Contain("Callers:0:Token").And.Contain("Callers:1:Name").And.NotContain("short");
    }

    [Fact]
    public async Task The_metrics_count_the_executions_by_outcome_and_the_sandboxes_in_use()
    {
        await using var host = await StartAsync();
        var meter = host.App.Services.GetRequiredService<ExecutorMetrics>().Meter;
        var outcomes = new List<string>();
        var inUse = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "prism.agents.sandbox.executor.executions")
            {
                lock (outcomes)
                {
                    outcomes.Add((string)tags.ToArray().Single(t => t.Key == "outcome").Value!);
                }
            }
        });
        listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => Interlocked.Add(ref inUse, value));
        listener.Start();

        await SendAsync(host, HttpMethod.Post, "execute", Execute("print hello"), TokenA);
        await SendAsync(host, HttpMethod.Post, "execute", Execute("error no\nexit 3"), TokenA);
        lock (outcomes)
        {
            outcomes.Should().Equal("succeeded", "failed");
        }

        inUse.Should().Be(0, "every sandbox taken was given back");
    }

    [Fact]
    public async Task A_name_with_an_escaped_slash_that_leaves_the_work_folder_is_refused()
    {
        await using var host = await StartAsync();
        var session = new string('e', 64);
        await SendAsync(host, HttpMethod.Post, $"sessions/{session}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, TokenA);
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(host.Address, $"sessions/{session}/files/sub%2F..%2F..%2Fescape.txt"))
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x")),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenA);
        (await host.Client.SendAsync(request, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var nested = new HttpRequestMessage(HttpMethod.Put, new Uri(host.Address, $"sessions/{session}/files/charts%2Fsales.csv"))
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("1,2")),
        };
        nested.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenA);
        (await host.Client.SendAsync(nested, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "a relative path of plain segments is a name");
    }

    [Fact]
    public async Task A_file_above_the_limit_and_a_request_without_a_length_are_refused_before_they_reach_the_sandbox()
    {
        await using var host = await StartAsync(settings: s => s["Prism:Agents:Sandbox:Executor:Limits:FileBytes"] = "8");
        var session = new string('f', 64);
        await SendAsync(host, HttpMethod.Post, $"sessions/{session}", new JsonObject { ["language"] = FakeSandboxProvider.Language }, TokenA);
        using var big = new HttpRequestMessage(HttpMethod.Put, new Uri(host.Address, $"sessions/{session}/files/big.bin")) { Content = new ByteArrayContent(new byte[64]) };
        big.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenA);
        using var answer = await host.Client.SendAsync(big, Ct);
        answer.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ReadAsync(answer))["control"]!.GetValue<string>().Should().Be("limits.fileBytes");

        var inline = Execute("print hello");
        inline["files"] = new JsonArray(new JsonObject { ["name"] = "big.bin", ["content"] = Convert.ToBase64String(new byte[64]) });
        (await SendAsync(host, HttpMethod.Post, "execute", inline, TokenA)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task A_level_above_the_providers_and_a_session_on_a_provider_without_sessions_are_refused()
    {
        await using var host = await StartAsync(new FakeSandboxProvider(SandboxIsolation.SharedKernel, capabilities: SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput));
        var message = Execute("print hello");
        message["minimumIsolation"] = "user-space-kernel";
        var refused = await SendAsync(host, HttpMethod.Post, "execute", message, TokenA);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ReadAsync(refused))["control"]!.GetValue<string>().Should().Be("isolation");
        var session = await SendAsync(host, HttpMethod.Post, "execute", Execute("print hello", new string('g', 64)), TokenA);
        (await ReadAsync(session))["control"]!.GetValue<string>().Should().Be("sessions");
        var capabilities = await ReadAsync(await SendAsync(host, HttpMethod.Get, "capabilities", null, TokenA));
        (capabilities["sessions"]!.GetValue<bool>(), capabilities["fileStreams"]!.GetValue<bool>(), capabilities["isolation"]!.GetValue<string>())
            .Should().Be((false, false, "shared-kernel"));
    }

    private static JsonObject Execute(string code, string? session = null)
    {
        var message = new JsonObject { ["language"] = FakeSandboxProvider.Language, ["code"] = code, ["timeoutMs"] = 30_000 };
        if (session is not null)
        {
            message["session"] = new JsonObject { ["id"] = session, ["idleSeconds"] = 600 };
        }

        return message;
    }

    private static async Task<HttpResponseMessage> SendAsync(ExecutorHost host, HttpMethod method, string path, JsonObject? body, string? token, CancellationToken? ct = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(host.Address, path));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await host.Client.SendAsync(request, ct ?? Ct);
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            return (JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)) as JsonObject)!;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            if (TimeProvider.System.GetElapsedTime(started) > TimeSpan.FromSeconds(30))
            {
                throw new TimeoutException("The condition did not hold within 30 seconds.");
            }

            await Task.Delay(20, Ct);
        }
    }
}
