using System.Net;
using Microsoft.Extensions.Time.Testing;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3, L06, section 4: a read is tried again and a write without an idempotency key is not; the breaker opens after consecutive failures
/// and half-opens after its time; a slow component cannot exhaust the host, by the time limits and the limit of calls in flight.</summary>
public sealed class PlaneResilienceTests
{
    private static Func<HttpRequestMessage> Get(string path = "thing") => () => PlaneTransport.Request(HttpMethod.Get, path);

    [Fact]
    public async Task A_read_is_tried_again_after_a_server_error_and_succeeds()
    {
        var calls = 0;
        var component = new RecordedComponent(_ => ++calls < 3 ? RecordedComponent.Status(HttpStatusCode.ServiceUnavailable) : RecordedComponent.Json("""{"ok":true}"""));
        using var transport = Transport(Components.Gateway, component);
        var answer = await transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
        answer.Bool("ok").Should().BeTrue();
        component.Requests.Should().HaveCount(3);
        component.Requests.Should().OnlyContain(r => r.Headers["Authorization"] == "Bearer prism-gateway:acme:user:ana");
    }

    [Fact]
    public async Task A_read_that_keeps_failing_is_unavailable_and_retryable()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Status(HttpStatusCode.BadGateway));
        using var transport = Transport(Components.Agents, component);
        var failure = await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        failure.Which.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
        failure.Which.Error.Retryable.Should().BeTrue();
        failure.Which.Error.Details["plane"].Should().Be("agent");
        component.Requests.Should().HaveCount(3, "a read is tried twice more");
    }

    [Fact]
    public async Task A_write_without_an_idempotency_key_is_not_tried_again()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Status(HttpStatusCode.ServiceUnavailable));
        using var transport = Transport(Components.Workflow, component);
        await FluentActions.Awaiting(() => transport.ExecuteAsync(Ana, () => PlaneTransport.Request(HttpMethod.Post, "events", new { topic = "t" }), PlaneCallKind.Write, null, Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnavailable);
        component.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_write_with_an_idempotency_key_is_tried_again_with_the_same_key()
    {
        var calls = 0;
        var component = new RecordedComponent(_ => ++calls == 1 ? throw new HttpRequestException("reset") : RecordedComponent.Json("{}"));
        using var transport = Transport(Components.Agents, component);
        await transport.ExecuteAsync(Ana, () => PlaneTransport.Request(HttpMethod.Post, "agents/a/runs", new { input = "x" }), PlaneCallKind.Write, null, Ct, idempotencyKey: "run-1");
        component.Requests.Should().HaveCount(2);
        component.Requests.Should().OnlyContain(r => r.Headers[PlaneTransport.IdempotencyHeader] == "run-1" && r.Body!.Contains("\"input\""));
    }

    [Fact]
    public async Task The_breaker_opens_after_consecutive_failures_and_half_opens_after_its_time()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-28T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var healthy = false;
        var component = new RecordedComponent(_ => healthy ? RecordedComponent.Json("{}") : RecordedComponent.Status(HttpStatusCode.InternalServerError));
        var options = Options();
        options.Retries = 0;
        using var transport = Transport(Components.Gateway, component, options, time);

        for (var i = 0; i < options.BreakerFailures; i++)
        {
            await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        }

        transport.Breaker.IsOpen.Should().BeTrue();
        (await transport.CheckAsync(Ct)).Reachable.Should().BeFalse("the health page shows an open circuit");
        var refused = await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        refused.Which.Error.Message.Should().Contain("circuit is open");
        component.Requests.Should().HaveCount(options.BreakerFailures, "an open circuit sends nothing");

        // Half-open: one call is let through; it fails, and the circuit opens again at once.
        time.Advance(options.BreakerOpenFor);
        await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        component.Requests.Should().HaveCount(options.BreakerFailures + 1);
        transport.Breaker.IsOpen.Should().BeTrue();

        // Half-open again: the try succeeds and the circuit closes.
        time.Advance(options.BreakerOpenFor);
        healthy = true;
        await transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
        transport.Breaker.IsOpen.Should().BeFalse();
        await transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
    }

    [Fact]
    public async Task A_refusal_of_the_component_does_not_count_against_the_breaker()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Json("""{"code":"auth.forbidden","detail":"no"}""", HttpStatusCode.Forbidden));
        var options = Options();
        options.BreakerFailures = 1;
        using var transport = Transport(Components.Agents, component, options);
        for (var i = 0; i < 3; i++)
        {
            await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, "runs.read", Ct)).Should().ThrowAsync<PlaneException>()
                .Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        }

        transport.Breaker.IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task A_slow_component_answers_with_unavailable_at_the_time_limit()
    {
        var component = new RecordedComponent(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return RecordedComponent.Json("{}");
        });
        var options = Options();
        options.ReadTimeout = TimeSpan.FromMilliseconds(100);
        options.Retries = 0;
        using var transport = Transport(Components.Workflow, component, options);
        var failure = await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        failure.Which.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
        failure.Which.Error.Message.Should().Contain("did not answer");
    }

    [Fact]
    public async Task A_slow_component_cannot_hold_more_calls_than_the_limit()
    {
        var release = new TaskCompletionSource();
        var component = new RecordedComponent(async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return RecordedComponent.Json("{}");
        });
        var options = Options();
        options.MaxConcurrentCalls = 2;
        using var transport = Transport(Components.Gateway, component, options);
        var first = transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
        var second = transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
        while (component.Requests.Count < 2)
        {
            await Task.Delay(10, Ct);
        }

        var third = await FluentActions.Awaiting(() => transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct)).Should().ThrowAsync<PlaneException>();
        third.Which.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
        third.Which.Error.Message.Should().Contain("2 calls already wait");
        component.Requests.Should().HaveCount(2, "the third call never reached the component");

        release.SetResult();
        await first;
        await second;
        await transport.JsonAsync(Ana, Get(), PlaneCallKind.Read, null, Ct);
    }

    [Fact]
    public async Task A_stream_is_outside_the_limit_and_has_no_time_limit_once_it_answers()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Sse("id: 1\nevent: a\ndata: {}\n\n"));
        var options = Options();
        options.MaxConcurrentCalls = 1;
        options.ReadTimeout = TimeSpan.FromMilliseconds(50);
        using var transport = Transport(Components.Agents, component, options);
        using var first = await transport.SendAsync(Ana, Get("events"), PlaneCallKind.Stream, null, Ct);
        using var second = await transport.SendAsync(Ana, Get("events"), PlaneCallKind.Stream, null, Ct);
        await Task.Delay(100, Ct);
        (await second.Content.ReadAsStringAsync(Ct)).Should().Contain("event: a");
    }

    [Fact]
    public async Task Health_is_asked_at_the_components_root_without_a_token()
    {
        var component = new RecordedComponent(r => r.PathAndQuery == "/health/ready" ? RecordedComponent.Json("{}") : RecordedComponent.Status(HttpStatusCode.NotFound));
        using var transport = Transport(Components.Agents, component, Options("agents-api"));
        var health = await transport.CheckAsync(Ct);
        health.Reachable.Should().BeTrue();
        health.Supported.Should().BeTrue();
        health.Version.Should().BeNull();
        component.Last.Headers.Should().NotContainKey("Authorization");

        using var down = Transport(Components.Agents, new RecordedComponent(_ => RecordedComponent.Status(HttpStatusCode.ServiceUnavailable)));
        (await down.CheckAsync(Ct)).Reachable.Should().BeFalse();
        using var gone = Transport(Components.Agents, new RecordedComponent(_ => throw new HttpRequestException("refused")));
        (await gone.CheckAsync(Ct)).Detail.Should().Contain("could not be reached");
    }

    [Fact]
    public async Task A_path_base_puts_every_route_under_it()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Json("{}"));
        using var transport = Transport(Components.Agents, component, Options("/agents-api/"));
        await transport.JsonAsync(Ana, Get("runs/r1"), PlaneCallKind.Read, null, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1");
    }

    [Fact]
    public void An_operation_is_named_in_snake_case() => PlaneTransport.Operation("GetRunRecordAsync").Should().Be("get_run_record");
}
