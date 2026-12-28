using System.Net;
using System.Text;
using Prism.Studio.Client;
using Prism.Studio.Client.Streams;

namespace Prism.Studio.Client.Tests;

/// <summary>T12.1: the stream reader of L10, section 14, in C#, as the web client's <c>sse.ts</c> is tested: a piece that splits a line, a CR/LF
/// pair or a character; resumption with <c>Last-Event-ID</c>; the <c>reconnect</c> event; a POST never repeated; the delays with jitter; a refusal
/// that ends the stream.</summary>
public sealed class StudioEventStreamTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_piece_may_split_a_line_a_CR_LF_pair_or_a_character()
    {
        var parser = new EventStreamParser();
        var text = "id: 1.0\r\nevent: content.delta\r\ndata: {\"text\":\"é\"}\r\n\r\n: comment\n\nevent: run.completed\ndata: {\"runId\":\"r\"}\n\n";
        foreach (var piece in new[] { text[..5], text[5..21], text[21..22], text[22..40], text[40..] })
        {
            parser.Push(piece);
        }

        var events = new List<ServerEvent>();
        while (parser.TryTake(out var e))
        {
            events.Add(e);
        }

        events.Select(e => e.Event).Should().Equal("content.delta", "run.completed");
        events[0].Id.Should().Be("1.0");
        events[0].Data.GetProperty("text").GetString().Should().Be("é");
        events[1].EndsRun.Should().BeTrue();
        parser.LastEventId.Should().Be("1.0");
    }

    [Fact]
    public void Data_that_is_not_JSON_is_kept_as_text_and_an_event_without_its_blank_line_is_dropped_at_the_end()
    {
        var parser = new EventStreamParser();
        parser.Push("data: plain\ndata: words\n\ndata: unfinished");
        parser.End();
        parser.TryTake(out var e).Should().BeTrue();
        e.Event.Should().Be("message");
        e.Data.GetString().Should().Be("plain\nwords");
        parser.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public void The_delays_are_half_a_second_then_doubling_to_eight_with_a_fifth_of_jitter()
    {
        StudioEventStream.RetryDelay(0, 0.5).Should().Be(TimeSpan.FromMilliseconds(500));
        StudioEventStream.RetryDelay(1, 0.5).Should().Be(TimeSpan.FromSeconds(1));
        StudioEventStream.RetryDelay(4, 0.5).Should().Be(TimeSpan.FromSeconds(8));
        StudioEventStream.RetryDelay(9, 0.5).Should().Be(TimeSpan.FromSeconds(8));
        StudioEventStream.RetryDelay(0, 0).Should().Be(TimeSpan.FromMilliseconds(400));
        StudioEventStream.RetryDelay(0, 0.999999).Should().Be(TimeSpan.FromMilliseconds(600));
    }

    [Fact]
    public async Task A_dropped_POST_resumes_at_the_runs_events_with_the_last_id_and_is_never_sent_twice()
    {
        var handler = new Scripted(
            _ => Stream("id: 1.0\nevent: run.started\ndata: {\"runId\":\"r-1\"}\n\nid: 1.1\nevent: content.delta\ndata: {\"text\":\"Hel\"}\n\n"),
            request => request.Headers.TryGetValues("Last-Event-ID", out var ids) && ids.Single() == "1.1"
                ? Stream("id: 1.2\nevent: content.delta\ndata: {\"text\":\"lo\"}\n\nid: 1.3\nevent: run.completed\ndata: {\"runId\":\"r-1\"}\n\n")
                : new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var client = StudioClient.Create(new StudioClientOptions { BaseAddress = new Uri("http://studio.test"), ApiKey = "k", Workspace = "acme", Transport = handler });
        var waits = new List<TimeSpan>();

        var events = await Collect(client.StreamRunAsync(() => new HttpRequestMessage(HttpMethod.Post, "api/v1/workspaces/acme/apps/help/runs"),
            new StreamOptions { Sleep = (delay, _) => { waits.Add(delay); return Task.CompletedTask; }, Random = () => 0.5 }, Ct));

        events.Select(e => e.Id).Should().Equal("1.0", "1.1", "1.2", "1.3");
        handler.Requests.Select(r => $"{r.Method} {r.RequestUri!.AbsolutePath}").Should().Equal("POST /api/v1/workspaces/acme/apps/help/runs", "GET /api/v1/workspaces/acme/runs/r-1/events");
        handler.Requests.Should().OnlyContain(r => r.Headers.Authorization!.Parameter == "k");
        waits.Should().Equal(TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task The_servers_reconnect_event_resumes_a_GET_with_the_last_id_and_starts_the_delays_again()
    {
        var handler = new Scripted(
            _ => Stream("id: 3.0\nevent: node.started\ndata: {}\n\nevent: reconnect\ndata: {}\n\n"),
            request => request.Headers.GetValues("Last-Event-ID").Single() == "3.0" ? Stream("id: 3.1\nevent: run.failed\ndata: {\"runId\":\"r\"}\n\n") : new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var client = StudioClient.Create(new StudioClientOptions { BaseAddress = new Uri("http://studio.test"), Workspace = "acme", Transport = handler });

        var events = await Collect(client.FollowRunAsync("r", options: new StreamOptions { Sleep = (_, _) => Task.CompletedTask }, ct: Ct));

        events.Select(e => e.Event).Should().Equal("node.started", "run.failed");
        handler.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task A_refusal_ends_the_stream_with_its_code_and_a_POST_without_a_run_is_not_resumed()
    {
        var refused = new Scripted(_ => Problem(HttpStatusCode.Forbidden, "studio.auth.forbidden", retryable: false));
        using (var client = StudioClient.Create(new StudioClientOptions { BaseAddress = new Uri("http://studio.test"), Workspace = "acme", Transport = refused }))
        {
            var act = () => Collect(client.FollowRunAsync("r", ct: Ct));
            (await act.Should().ThrowAsync<StudioApiException>()).Which.Code.Should().Be("studio.auth.forbidden");
            refused.Requests.Should().ContainSingle();
        }

        var dropped = new Scripted(_ => Stream(": open\n\n"));
        using (var client = StudioClient.Create(new StudioClientOptions { BaseAddress = new Uri("http://studio.test"), Workspace = "acme", Transport = dropped }))
        {
            var act = () => Collect(client.StreamRunAsync(() => new HttpRequestMessage(HttpMethod.Post, "api/v1/workspaces/acme/apps/help/runs"), ct: Ct));
            await act.Should().ThrowAsync<StreamInterruptedException>();
            dropped.Requests.Should().ContainSingle("a POST is never sent twice");
        }
    }

    [Fact]
    public async Task A_retryable_failure_is_retried_up_to_the_limit()
    {
        var handler = new Scripted(_ => Problem(HttpStatusCode.ServiceUnavailable, "studio.plane.unavailable", retryable: true));
        using var client = StudioClient.Create(new StudioClientOptions { BaseAddress = new Uri("http://studio.test"), Workspace = "acme", Transport = handler });

        var act = () => Collect(client.FollowRunAsync("r", options: new StreamOptions { MaxRetries = 3, Sleep = (_, _) => Task.CompletedTask }, ct: Ct));

        (await act.Should().ThrowAsync<StreamInterruptedException>()).Which.InnerException.Should().BeOfType<StudioApiException>();
        handler.Requests.Should().HaveCount(4);
    }

    [Fact]
    public async Task A_problem_is_read_with_its_code_fields_details_and_retry_time()
    {
        var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = new StringContent("""
                {"type":"x","title":"Unmapped.","status":422,"code":"studio.import.unmapped","detail":"The package needs a credential.","retryable":false,"traceId":"t-1",
                 "errors":[{"field":"credential:orders-key","code":"unmapped","message":"the credential"}],"details":{"missing":"credential:orders-key"},"retryAfterSeconds":7}
                """, Encoding.UTF8, "application/problem+json"),
        };

        var problem = await StudioApiException.ReadAsync(response, Ct);

        (problem.Status, problem.Code, problem.Retryable, problem.TraceId).Should().Be((HttpStatusCode.UnprocessableEntity, "studio.import.unmapped", false, "t-1"));
        problem.Errors.Should().ContainSingle().Which.Field.Should().Be("credential:orders-key");
        problem.Details["missing"].Should().Be("credential:orders-key");
        problem.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
        problem.Describe().Should().Be("The package needs a credential. (studio.import.unmapped, trace t-1)");
        (await StudioApiException.ReadAsync(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") }, Ct)).Should()
            .Match<StudioApiException>(p => p.Code == "studio.internal" && p.Retryable);
    }

    private static async Task<List<ServerEvent>> Collect(IAsyncEnumerable<ServerEvent> events)
    {
        var all = new List<ServerEvent>();
        await foreach (var e in events)
        {
            all.Add(e);
        }

        return all;
    }

    private static HttpResponseMessage Stream(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/event-stream") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code, bool retryable) => new(status)
    {
        Content = new StringContent($$"""{"title":"No.","status":{{(int)status}},"code":"{{code}}","retryable":{{(retryable ? "true" : "false")}}}""", Encoding.UTF8, "application/problem+json"),
    };

    /// <summary>Answers each request with the next script, the last one again once they run out.</summary>
    private sealed class Scripted(params Func<HttpRequestMessage, HttpResponseMessage>[] scripts) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(scripts[Math.Min(Requests.Count - 1, scripts.Length - 1)](request));
        }
    }
}
