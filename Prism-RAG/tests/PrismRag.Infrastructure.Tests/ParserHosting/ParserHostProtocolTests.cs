using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Unit")]
public sealed class ParserHostProtocolTests
{
    private static readonly ParserHostMessage[] _messages =
    [
        new ReadyMessage(ParserHostProtocol.Version, 4321, ["pdf.layout"], ["layout.onnx"]),
        new ParseMessage
        {
            Id = "op-1",
            ParserId = "pdf.layout",
            Workspace = "ws",
            Document = "doc",
            File = new ParserHostFile("report.pdf", "pdf", 1234, "application/pdf", new string('a', 64)),
            SourcePath = "/tmp/x/source.pdf",
            OutputDirectory = "/tmp/x/out",
            Options = new ParserHostParseOptions(JsonDocument.Parse("""{"dpi":200}""").RootElement, "en", 10, RemoveHeadersAndFooters: false),
        },
        new AnalyzePageMessage { Id = "op-2", AnalyzerId = "layout.onnx", ImagePath = "/tmp/p.png", OutputDirectory = "/tmp/out", PageIndex = 3, Width = 100, Height = 200, Dpi = 200, Languages = ["de"], RecogniseTables = false },
        new PingMessage { Id = "op-3" },
        new CancelMessage { Id = "op-1" },
        new ShutdownMessage(),
        new ProgressMessage("parse", 0.5, "page 3 of 6") { Id = "op-1" },
        new ResultMessage { Id = "op-1", ResultFile = "parsed.json", Blobs = [new ParserHostBlob("ws/a/doc/b/img/c.png", "blobs/00001", "image/png")] },
        new ErrorMessage(ParserHostErrorKind.Transient, "Busy.", "parse.busy") { Id = "op-1" },
    ];

    private static string Json(ParserHostMessage message) => JsonSerializer.Serialize(message, ParserHostProtocol.SerializerOptions);

    private static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    private static async Task<byte[]> WrittenAsync(params ParserHostMessage[] messages)
    {
        using var stream = new MemoryStream();
        using var writer = new ParserHostFrameWriter(stream);
        foreach (var message in messages)
        {
            await writer.WriteAsync(message, TestContext.Current.CancellationToken);
        }

        return stream.ToArray();
    }

    [Fact]
    public async Task Every_message__reads_back_as_it_was_written()
    {
        var reader = new ParserHostFrameReader(new MemoryStream(await WrittenAsync(_messages)));

        foreach (var expected in _messages)
        {
            var read = await reader.ReadAsync(TestContext.Current.CancellationToken);
            read.Should().BeOfType(expected.GetType());
            Json(read!).Should().Be(Json(expected));
        }

        (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeNull("the stream ends between messages");
    }

    [Fact]
    public async Task A_message_that_arrives_a_byte_at_a_time__is_reassembled()
    {
        var reader = new ParserHostFrameReader(new TrickleStream(await WrittenAsync(_messages[1], _messages[7])));

        Json((await reader.ReadAsync(TestContext.Current.CancellationToken))!).Should().Be(Json(_messages[1]));
        Json((await reader.ReadAsync(TestContext.Current.CancellationToken))!).Should().Be(Json(_messages[7]));
    }

    [Theory]
    [InlineData(ParserHostProtocol.MaximumFrameLength + 1)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task A_length_outside_the_limits__is_rejected(int length)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header, length);

        var read = async () => await new ParserHostFrameReader(new MemoryStream(header)).ReadAsync(TestContext.Current.CancellationToken);

        await read.Should().ThrowAsync<ParserHostProtocolException>().WithMessage("*announced*");
    }

    [Fact]
    public async Task A_message_longer_than_the_limit__is_not_written()
    {
        using var stream = new MemoryStream();
        using var writer = new ParserHostFrameWriter(stream);

        var write = async () => await writer.WriteAsync(new ProgressMessage("parse", 0, new string('x', ParserHostProtocol.MaximumFrameLength)), TestContext.Current.CancellationToken);

        await write.Should().ThrowAsync<ParserHostProtocolException>().WithMessage("*longer than the protocol allows*");
        stream.Length.Should().Be(0);
    }

    [Fact]
    public async Task A_reader_with_a_lower_limit__rejects_a_longer_message()
    {
        var read = async () => await new ParserHostFrameReader(new MemoryStream(await WrittenAsync(_messages[1])), maximumFrameLength: 16).ReadAsync(TestContext.Current.CancellationToken);

        await read.Should().ThrowAsync<ParserHostProtocolException>();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task A_stream_that_ends_inside_a_message__is_rejected(int kept)
    {
        var frame = await WrittenAsync(new PingMessage { Id = "a" });

        var read = async () => await new ParserHostFrameReader(new MemoryStream(frame[..kept])).ReadAsync(TestContext.Current.CancellationToken);

        await read.Should().ThrowAsync<ParserHostProtocolException>().WithMessage("The stream ended inside*");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"type":"teleport","id":"a"}""")]
    [InlineData("""{"id":"a"}""")]
    [InlineData("null")]
    public async Task A_body_that_is_not_a_message__is_rejected(string body)
    {
        var read = async () => await new ParserHostFrameReader(new MemoryStream(Frame(body))).ReadAsync(TestContext.Current.CancellationToken);

        await read.Should().ThrowAsync<ParserHostProtocolException>();
    }

    [Fact]
    public void The_handshake__takes_a_ready_message_of_this_version()
    {
        var ready = new ReadyMessage(ParserHostProtocol.Version, 1, [], []);

        ParserHostProtocol.CheckHandshake(ready).Should().BeSameAs(ready);
    }

    [Fact]
    public void A_version_mismatch__is_rejected()
    {
        var check = () => ParserHostProtocol.CheckHandshake(new ReadyMessage(ParserHostProtocol.Version + 1, 1, [], []));

        check.Should().Throw<ParserHostProtocolException>().WithMessage($"*version {ParserHostProtocol.Version + 1}*different builds*");
    }

    [Fact]
    public void A_child_that_ends_or_begins_with_another_message__fails_the_handshake()
    {
        FluentActions.Invoking(() => ParserHostProtocol.CheckHandshake(null)).Should().Throw<ParserHostProtocolException>().WithMessage("*ended before*");
        FluentActions.Invoking(() => ParserHostProtocol.CheckHandshake(new PingMessage())).Should().Throw<ParserHostProtocolException>().WithMessage("*PingMessage*");
    }

    [Fact]
    public void The_exception__has_the_usual_constructors()
    {
        new ParserHostProtocolException().Message.Should().NotBeEmpty();
        new ParserHostProtocolException("a", new InvalidOperationException("b")).InnerException.Should().BeOfType<InvalidOperationException>();
        new ParserHostFaultException().Diagnostics.Should().BeEmpty();
        new ParserHostFaultException("a").Message.Should().Be("a");
        new ParserHostFaultException("a", new InvalidOperationException("b")).InnerException.Should().NotBeNull();
        new ParserHostFaultException(ParserHostFaultReason.MemoryLimit, "a", "stderr").Should().BeEquivalentTo(new { Reason = ParserHostFaultReason.MemoryLimit, Diagnostics = "stderr" });
    }
}
