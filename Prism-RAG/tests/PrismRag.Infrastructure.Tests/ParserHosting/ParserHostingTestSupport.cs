using System.Collections.Concurrent;
using PrismRag.Abstractions.Documents;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

/// <summary>A parser host process that answers as the test says, and records what it was asked.</summary>
internal sealed class FakeChild(int processId, Func<ParserHostMessage, IProgress<ProgressMessage>?, CancellationToken, Task<ParserHostMessage>> answer) : IParserHostChild
{
    private int _served;

    public int ProcessId { get; } = processId;

    public bool Healthy { get; set; } = true;

    public bool IsHealthy => Healthy && !Disposed;

    public int RequestsServed => _served;

    public bool Disposed { get; private set; }

    public ConcurrentQueue<ParserHostMessage> Requests { get; } = new();

    public void Serve(int requests) => _served = requests;

    public async Task<ParserHostMessage> SendAsync(ParserHostMessage request, IProgress<ProgressMessage>? progress, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        Interlocked.Increment(ref _served);
        return await answer(request, progress, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Starts fake children, one process id after another, or fails while <see cref="Failure"/> is set.</summary>
internal sealed class FakeChildFactory(Func<ParserHostMessage, IProgress<ProgressMessage>?, CancellationToken, Task<ParserHostMessage>>? answer = null) : IParserHostChildFactory
{
    private int _next = 100;

    public ConcurrentQueue<FakeChild> Started { get; } = new();

    public string? Failure { get; set; }

    public Task<IParserHostChild> StartAsync(CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            throw new ParserHostFaultException(ParserHostFaultReason.StartFailed, failure);
        }

        var child = new FakeChild(Interlocked.Increment(ref _next), answer ?? ((request, _, _) => Task.FromResult<ParserHostMessage>(new ResultMessage { Id = request.Id })));
        Started.Enqueue(child);
        return Task.FromResult<IParserHostChild>(child);
    }
}

/// <summary>A parser that asks for the parser host; it is never called in this process.</summary>
internal sealed class IsolatedParser(string id = "test.isolated", IsolationMode isolation = IsolationMode.ParserHost) : IDocumentParser
{
    public ParserDescriptor Descriptor { get; } = new() { Id = id, DisplayName = id, Version = "1.0", Formats = ["iso"], Isolation = isolation };

    public bool CanParse(SourceFileInfo file, ParserOptions options) => file.Extension == "iso";

    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("An isolated parser does not run in the worker.");
}

/// <summary>A layout analyser for the plugin registry; it is never called.</summary>
internal sealed class IdleLayoutAnalyzer : ILayoutAnalyzer
{
    public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "test.layout", DisplayName = "Test layout" };

    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken) => Task.FromResult(new PageLayout(page.PageIndex, []));
}

/// <summary>A stream that gives at most one byte per read, as a pipe may.</summary>
internal sealed class TrickleStream(byte[] content) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => content.Length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= content.Length || count == 0)
        {
            return 0;
        }

        buffer[offset] = content[_position++];
        return 1;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position >= content.Length || buffer.Length == 0)
        {
            return ValueTask.FromResult(0);
        }

        buffer.Span[0] = content[_position++];
        return ValueTask.FromResult(1);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
