using System.IO.Pipelines;
using System.Net;
using System.Text;

namespace PrismRag.Client.Tests;

[Trait("Category", "Unit")]
public sealed class ServerSentEventReaderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // The client as PrismRagClient builds it, over a scripted transport.
    private static HttpClient StreamingClient(HttpMessageHandler transport) =>
        PrismRagClient.CreateHttpClient(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "prismrag_test", MaxRetries = 0, Transport = transport }); // secret-scan:ignore — a fixture key

    private static async Task<List<ServerEvent>> ReadAllAsync(string text)
    {
        var reader = new ServerSentEventReader(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        var events = new List<ServerEvent>();
        await foreach (var item in reader.ReadAsync(Cancellation))
        {
            events.Add(item);
        }

        return events;
    }

    [Fact]
    public async Task Parses_the_id_the_type_and_the_data()
    {
        var events = await ReadAllAsync("id: 41\nevent: progress\ndata: {\"done\":3}\n\n");

        events.Should().Equal(new ServerEvent("41", "progress", "{\"done\":3}"));
    }

    [Fact]
    public async Task Joins_data_over_several_lines_and_names_an_untyped_event_message()
    {
        var events = await ReadAllAsync("data: first\ndata: second\n\n");

        events.Should().Equal(new ServerEvent(null, "message", "first\nsecond"));
    }

    [Fact]
    public async Task Skips_the_comments_the_server_sends_as_heartbeats()
    {
        var reader = new ServerSentEventReader(new MemoryStream(Encoding.UTF8.GetBytes(": heartbeat\n\nid: 1\ndata: x\n\n: heartbeat\n\nretry: 250\n\n")));
        var events = new List<ServerEvent>();
        await foreach (var item in reader.ReadAsync(Cancellation))
        {
            events.Add(item);
        }

        events.Should().Equal(new ServerEvent("1", "message", "x"));
        reader.LastEventId.Should().Be("1");
        reader.ReconnectionInterval.Should().Be(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task Cancellation_stops_reading()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("data: one\n\n"), Cancellation);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var reader = new ServerSentEventReader(pipe.Reader.AsStream());
        var read = new List<ServerEvent>();

        var reading = async () =>
        {
            await foreach (var item in reader.ReadAsync(cancellation.Token))
            {
                read.Add(item);
                await cancellation.CancelAsync();
            }
        };

        await reading.Should().ThrowAsync<OperationCanceledException>();
        read.Should().ContainSingle();
    }

    [Fact]
    public async Task Reconnect__sends_the_id_of_the_last_event_seen()
    {
        var transport = new ScriptedTransport(
            _ => new ScriptedTransport.Answer("id: 7\ndata: seven\n\n", Drops: true),
            _ => new ScriptedTransport.Answer("id: 8\ndata: eight\n\n"));
        using var client = StreamingClient(transport);

        var events = new List<ServerEvent>();
        await foreach (var item in client.StreamEventsAsync(new Uri("/api/v1/operations/1/events", UriKind.Relative), new ServerEventStreamOptions { RetryDelay = TimeSpan.Zero }, Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Data).Should().Equal("seven", "eight");
        transport.Requests.Should().HaveCount(2, "a stream the server ends is not reopened");
        transport.Requests[0].LastEventId.Should().BeNull();
        transport.Requests[1].LastEventId.Should().Be("7");
        transport.Requests.Should().OnlyContain(request => request.Accept == "text/event-stream");
    }

    [Fact]
    public async Task Resumes_after_the_id_it_is_given_and_gives_up_after_its_retries()
    {
        var transport = new ScriptedTransport(_ => new ScriptedTransport.Answer(string.Empty, Drops: true));
        using var client = StreamingClient(transport);

        var reading = async () =>
        {
            await foreach (var _ in client.StreamEventsAsync(new Uri("/events", UriKind.Relative), new ServerEventStreamOptions { LastEventId = "3", Retries = 2, RetryDelay = TimeSpan.Zero }, Cancellation))
            {
            }
        };

        await reading.Should().ThrowAsync<IOException>();
        transport.Requests.Should().HaveCount(3);
        transport.Requests.Should().OnlyContain(request => request.LastEventId == "3");
    }

    [Fact]
    public async Task A_refused_stream__surfaces_its_status()
    {
        var transport = new ScriptedTransport(_ => new ScriptedTransport.Answer(string.Empty, Status: HttpStatusCode.NotFound));
        using var client = StreamingClient(transport);

        var reading = async () =>
        {
            await foreach (var _ in client.StreamEventsAsync(new Uri("/events", UriKind.Relative), cancellationToken: Cancellation))
            {
            }
        };

        (await reading.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

/// <summary>Answers each request with the next scripted body; a body that drops fails with an I/O error after its text.</summary>
internal sealed class ScriptedTransport(params Func<HttpRequestMessage, ScriptedTransport.Answer>[] answers) : HttpMessageHandler
{
    private int _next;

    public List<(string? LastEventId, string? Accept)> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.Headers.TryGetValues("Last-Event-ID", out var ids) ? ids.Single() : null, request.Headers.Accept.ToString()));
        var answer = answers[Math.Min(_next++, answers.Length - 1)](request);
        var body = Encoding.UTF8.GetBytes(answer.Text);
        return Task.FromResult(new HttpResponseMessage(answer.Status)
        {
            Content = new StreamContent(answer.Drops ? new DroppingStream(body) : new MemoryStream(body)),
        });
    }

    public sealed record Answer(string Text, bool Drops = false, HttpStatusCode Status = HttpStatusCode.OK);

    /// <summary>Reads its text, then fails as a connection that drops does.</summary>
    private sealed class DroppingStream(byte[] text) : MemoryStream(text)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            return read > 0 ? read : throw new IOException("The connection dropped.");
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 ? read : throw new IOException("The connection dropped.");
        }
    }
}
