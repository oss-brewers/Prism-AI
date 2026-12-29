using System.Net;
using System.Text;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Client.Tests;

[Trait("Category", "Unit")]
public sealed class ClientHandlerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Answers each request with the function given, and keeps what it was sent.</summary>
    private sealed class Recording(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Options__set_the_timeout_and_refuse_a_negative_retry_count()
    {
        using var http = PrismRagClient.CreateHttpClient(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Timeout = TimeSpan.FromSeconds(7) });

        http.Timeout.Should().Be(TimeSpan.FromSeconds(7));
        FluentActions.Invoking(() => PrismRagClient.CreateHttpClient(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), MaxRetries = -1 }))
            .Should().Throw<ArgumentOutOfRangeException>();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_stream__resumes_from_the_last_id_the_server_sent_and_waits_as_it_asked()
    {
        var calls = 0;
        var transport = new Recording(request =>
        {
            calls++;
            var body = calls == 1 ? "retry: 1\nid: 4\ndata: four\n\n" : "data: five\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(calls == 1 ? new DroppingAfter(body) : new MemoryStream(Encoding.UTF8.GetBytes(body))) };
        });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Transport = transport, MaxRetries = 0 });

        var events = new List<ServerEvent>();
        await foreach (var item in client.StreamEventsAsync("/api/v1/operations/1/events", cancellationToken: Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Data).Should().Equal("four", "five");
        transport.Requests[1].Headers.GetValues("Last-Event-ID").Single().Should().Be("4");
        FluentActions.Invoking(() => client.StreamEventsAsync(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task A_posted_stream__sends_the_body_and_reads_the_events__and_a_refusal_is_thrown_as_its_problem()
    {
        const string Stream = "event: delta\ndata: {\"text\":\"Hi\"}\n\nevent: done\ndata: {}\n\n";
        string? sent = null;
        var transport = new Recording(request =>
        {
            sent = request.Content!.ReadAsStringAsync(Cancellation).GetAwaiter().GetResult();
            return sent.Contains("refused", StringComparison.Ordinal)
                ? Json("""{ "status": 400, "title": "Failed", "detail": "Write a prompt.", "code": "validation.failed" }""", HttpStatusCode.BadRequest)
                : sent.Contains("broken", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("upstream", Encoding.UTF8, "text/plain") }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Stream, Encoding.UTF8, "text/event-stream") };
        });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Transport = transport, MaxRetries = 0 });

        var events = new List<ServerEvent>();
        await foreach (var item in client.PostEventsAsync("/api/v1/retrieval", new RetrievalRequest { Question = "Hello" }, Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Event).Should().Equal("delta", "done");
        sent.Should().Contain("\"question\":\"Hello\"");
        transport.Requests[0].Headers.Accept.ToString().Should().Contain("text/event-stream");
        var refused = async () => await client.PostEventsAsync("/api/v1/retrieval", new RetrievalRequest { Question = "refused" }, Cancellation).ToListAsync(Cancellation);
        var problem = (await refused.Should().ThrowAsync<Problem>()).Which;
        problem.Code.Should().Be("validation.failed");
        problem.ResponseStatusCode.Should().Be(400);
        var broken = async () => await client.PostEventsAsync("/api/v1/retrieval", new RetrievalRequest { Question = "broken" }, Cancellation).ToListAsync(Cancellation);
        (await broken.Should().ThrowAsync<Problem>()).Which.ResponseStatusCode.Should().Be(502);
    }

    private sealed class DroppingAfter(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 ? read : throw new IOException("The connection dropped.");
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ProblemsTests
{
    [Fact]
    public void Describe__puts_the_detail_the_code_the_fields_and_the_trace_in_one_line()
    {
        var problem = new Problem { Detail = "Check the fields.", Code = "validation.failed", TraceId = "4bf9", Errors = new Problem_errors() };
        problem.Errors.AdditionalData["scopes"] = new List<object> { "Choose a scope.", "Scopes are lower case." };
        problem.Errors.AdditionalData["name"] = "Enter a name.";
        problem.Errors.AdditionalData["limit"] = 3;

        problem.Describe().Should().Be("Check the fields. (validation.failed) limit: 3 name: Enter a name. scopes: Choose a scope. Scopes are lower case. [trace 4bf9]");
    }

    [Fact]
    public void Describe__falls_back_to_the_title_then_the_status()
    {
        new Problem { Title = "Not Found" }.Describe().Should().Be("Not Found");
        new Problem { ResponseStatusCode = 502 }.Describe().Should().Be("The request failed with 502.");
        new Problem().FieldErrors().Should().BeEmpty();
    }
}
