using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// The protocol between a worker and its parser host (design document 05, section 5.3): JSON messages over the child's
/// standard input and output, each preceded by its length as a four-byte big-endian integer. The child announces itself
/// with <see cref="ReadyMessage"/>; the worker then sends one operation at a time (<c>parse</c>, <c>analyze-page</c>,
/// <c>ping</c>), may cancel it, and ends with <c>shutdown</c>. Each operation is answered by any number of
/// <c>progress</c> messages and one <c>result</c> or <c>error</c>. No large payload crosses the pipe: files are passed
/// by path.
/// </summary>
public static class ParserHostProtocol
{
    /// <summary>The version of the protocol. A child that announces another is not used.</summary>
    public const int Version = 1;

    /// <summary>The longest message either side accepts, in bytes.</summary>
    public const int MaximumFrameLength = 4 * 1024 * 1024;

    /// <summary>How messages are written as JSON.</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    /// <summary>Checks the first message of a child: it must be <see cref="ReadyMessage"/> of this protocol version.</summary>
    /// <exception cref="ParserHostProtocolException">It is another message, or another version.</exception>
    public static ReadyMessage CheckHandshake(ParserHostMessage? message) => message switch
    {
        ReadyMessage { ProtocolVersion: Version } ready => ready,
        ReadyMessage ready => throw new ParserHostProtocolException(
            $"The parser host speaks protocol version {ready.ProtocolVersion}, and this host speaks version {Version}. The parser host and the worker come from different builds."),
        null => throw new ParserHostProtocolException("The parser host ended before it announced itself."),
        _ => throw new ParserHostProtocolException($"The parser host began with a '{message.GetType().Name}' message instead of announcing itself."),
    };
}

/// <summary>A message that breaks the protocol: too long, not JSON, of an unknown type, or out of turn.</summary>
public sealed class ParserHostProtocolException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ParserHostProtocolException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ParserHostProtocolException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ParserHostProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Reads messages from a stream, reassembling a message that arrives in parts.</summary>
/// <param name="stream">The stream, which the caller owns.</param>
/// <param name="maximumFrameLength">The longest message accepted, in bytes.</param>
public sealed class ParserHostFrameReader(Stream stream, int maximumFrameLength = ParserHostProtocol.MaximumFrameLength)
{
    private readonly byte[] _header = new byte[sizeof(int)];

    /// <summary>Reads the next message, or returns null when the stream ends between messages.</summary>
    /// <exception cref="ParserHostProtocolException">The stream ends inside a message, or the message is too long or not a message.</exception>
    public async ValueTask<ParserHostMessage?> ReadAsync(CancellationToken cancellationToken)
    {
        var read = await ReadAtLeastAsync(_header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < _header.Length)
        {
            throw new ParserHostProtocolException("The stream ended inside the length of a message.");
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(_header);
        if (length <= 0 || length > maximumFrameLength)
        {
            throw new ParserHostProtocolException($"A message of {length} bytes was announced; a message has 1 to {maximumFrameLength} bytes.");
        }

        var body = new byte[length];
        if (await ReadAtLeastAsync(body, cancellationToken).ConfigureAwait(false) < length)
        {
            throw new ParserHostProtocolException($"The stream ended inside a message of {length} bytes.");
        }

        try
        {
            return JsonSerializer.Deserialize<ParserHostMessage>(body, ParserHostProtocol.SerializerOptions)
                ?? throw new ParserHostProtocolException("A message was empty.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new ParserHostProtocolException($"A message could not be read: {exception.Message}", exception);
        }
    }

    private async ValueTask<int> ReadAtLeastAsync(byte[] buffer, CancellationToken cancellationToken) =>
        await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
}

/// <summary>Writes messages to a stream, one whole message at a time, from any number of callers.</summary>
/// <param name="stream">The stream, which the caller owns.</param>
public sealed class ParserHostFrameWriter(Stream stream) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Writes a message and flushes the stream.</summary>
    /// <exception cref="ParserHostProtocolException">The message is longer than the protocol allows.</exception>
    public async ValueTask WriteAsync(ParserHostMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var body = JsonSerializer.SerializeToUtf8Bytes(message, ParserHostProtocol.SerializerOptions);
        if (body.Length > ParserHostProtocol.MaximumFrameLength)
        {
            throw new ParserHostProtocolException($"A message of {body.Length} bytes is longer than the protocol allows ({ParserHostProtocol.MaximumFrameLength}).");
        }

        var frame = new byte[sizeof(int) + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, sizeof(int));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}

/// <summary>A message between a worker and its parser host. <see cref="Id"/> names the operation a reply belongs to.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ReadyMessage), "ready")]
[JsonDerivedType(typeof(ParseMessage), "parse")]
[JsonDerivedType(typeof(AnalyzePageMessage), "analyze-page")]
[JsonDerivedType(typeof(ThumbnailMessage), "thumbnail")]
[JsonDerivedType(typeof(RenderPagesMessage), "render-pages")]
[JsonDerivedType(typeof(PingMessage), "ping")]
[JsonDerivedType(typeof(CancelMessage), "cancel")]
[JsonDerivedType(typeof(ShutdownMessage), "shutdown")]
[JsonDerivedType(typeof(ProgressMessage), "progress")]
[JsonDerivedType(typeof(ResultMessage), "result")]
[JsonDerivedType(typeof(ErrorMessage), "error")]
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public abstract record ParserHostMessage
{
    /// <summary>The operation: given by the worker, repeated by every reply to it.</summary>
    public string? Id { get; init; }
}

/// <summary>The first message of a child: its protocol version and what it can run.</summary>
/// <param name="ProtocolVersion">The version of the protocol it speaks.</param>
/// <param name="ProcessId">Its process id.</param>
/// <param name="Parsers">The ids of the parsers it loaded.</param>
/// <param name="Analyzers">The ids of the layout analysers it loaded.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ReadyMessage(int ProtocolVersion, int ProcessId, IReadOnlyList<string> Parsers, IReadOnlyList<string> Analyzers) : ParserHostMessage;

/// <summary>What is known about the file to parse.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="Extension">The lower-case extension without the dot.</param>
/// <param name="Length">The length in bytes.</param>
/// <param name="MediaType">The media type the platform detected.</param>
/// <param name="Hash">The SHA-256 of the content, in lower-case hexadecimal.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserHostFile(string FileName, string Extension, long Length, string? MediaType = null, string? Hash = null);

/// <summary>How to parse, as <see cref="Abstractions.Documents.ParserOptions"/> says.</summary>
/// <param name="Settings">The settings of the parser.</param>
/// <param name="Language">The language to expect.</param>
/// <param name="MaximumPages">The most pages to read.</param>
/// <param name="RemoveHeadersAndFooters">False to keep running headers and footers.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserHostParseOptions(JsonElement? Settings = null, string? Language = null, int? MaximumPages = null, bool RemoveHeadersAndFooters = true);

/// <summary>
/// Parse a file. The source is at <see cref="SourcePath"/>; the child writes the parsed document and every blob the parser
/// stores into <see cref="OutputDirectory"/>, and names them in its <see cref="ResultMessage"/>.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParseMessage : ParserHostMessage
{
    /// <summary>The parser to use.</summary>
    public required string ParserId { get; init; }

    /// <summary>The workspace of the document.</summary>
    public required string Workspace { get; init; }

    /// <summary>The document.</summary>
    public required string Document { get; init; }

    /// <summary>What is known about the file.</summary>
    public required ParserHostFile File { get; init; }

    /// <summary>The full path of the source.</summary>
    public required string SourcePath { get; init; }

    /// <summary>The full path of the folder the results go to.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>How to parse.</summary>
    public ParserHostParseOptions Options { get; init; } = new();
}

/// <summary>Analyse the layout of one page image. The child writes the <see cref="Abstractions.Documents.PageLayout"/> into the output folder.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record AnalyzePageMessage : ParserHostMessage
{
    /// <summary>The layout analyser to use.</summary>
    public required string AnalyzerId { get; init; }

    /// <summary>The full path of the encoded page image.</summary>
    public required string ImagePath { get; init; }

    /// <summary>The full path of the folder the result goes to.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>The page, counted from zero.</summary>
    public int PageIndex { get; init; }

    /// <summary>The media type of the image.</summary>
    public string MediaType { get; init; } = "image/png";

    /// <summary>The width in pixels.</summary>
    public int Width { get; init; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; init; }

    /// <summary>The resolution the page was rendered at.</summary>
    public int Dpi { get; init; }

    /// <summary>The languages to expect.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>False to skip table structure.</summary>
    public bool RecogniseTables { get; init; } = true;

    /// <summary>False to skip text recognition.</summary>
    public bool RecogniseText { get; init; } = true;
}

/// <summary>
/// Render the thumbnail of a file (WP-5.5). The child writes a <see cref="ThumbnailResult"/> and the image into the output
/// folder, or answers with no result file when the file has nothing to show.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ThumbnailMessage : ParserHostMessage
{
    /// <summary>The thumbnail renderer to use.</summary>
    public required string RendererId { get; init; }

    /// <summary>What is known about the file.</summary>
    public required ParserHostFile File { get; init; }

    /// <summary>The full path of the source.</summary>
    public required string SourcePath { get; init; }

    /// <summary>The full path of the folder the result goes to.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>The longest side of the thumbnail, in pixels.</summary>
    public int MaximumEdge { get; init; } = 256;
}

/// <summary>What a thumbnail operation wrote: the image file, relative to the output folder, its media type and its size.</summary>
/// <param name="File">The image file.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ThumbnailResult(string File, string MediaType, int Width, int Height);

/// <summary>
/// Render pages of a file as images (WP-5.6). The child writes each page's PNG and the list of <see cref="RenderedPage"/>s
/// into the output folder.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RenderPagesMessage : ParserHostMessage
{
    /// <summary>The page renderer to use.</summary>
    public required string RendererId { get; init; }

    /// <summary>What is known about the file.</summary>
    public required ParserHostFile File { get; init; }

    /// <summary>The full path of the source.</summary>
    public required string SourcePath { get; init; }

    /// <summary>The full path of the folder the result goes to.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>The pages, counted from zero.</summary>
    public IReadOnlyList<int> PageIndexes { get; init; } = [];

    /// <summary>The resolution.</summary>
    public int Dpi { get; init; } = 150;
}

/// <summary>A page a render operation wrote: its image file, relative to the output folder, and its size.</summary>
/// <param name="PageIndex">The page, counted from zero.</param>
/// <param name="File">The image file.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
/// <param name="Dpi">The resolution it was rendered at.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RenderedPage(int PageIndex, string File, string MediaType, int Width, int Height, int Dpi);

/// <summary>Is the child responsive? Answered by an empty <see cref="ResultMessage"/>.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PingMessage : ParserHostMessage;

/// <summary>Stop the operation <see cref="ParserHostMessage.Id"/>; it ends with an <see cref="ErrorMessage"/> of kind <see cref="ParserHostErrorKind.Cancelled"/>.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CancelMessage : ParserHostMessage;

/// <summary>Stop what is running and exit.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ShutdownMessage : ParserHostMessage;

/// <summary>How far an operation has come.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Fraction">The share done, from 0 to 1.</param>
/// <param name="Message">What it is doing.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ProgressMessage(string Stage, double Fraction, string? Message = null) : ParserHostMessage;

/// <summary>A blob the parser stored, written to a file of the output folder instead.</summary>
/// <param name="Key">The key the parser stored it under.</param>
/// <param name="File">The file, relative to the output folder.</param>
/// <param name="ContentType">The media type the parser gave.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParserHostBlob(string Key, string File, string? ContentType = null);

/// <summary>An operation succeeded.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResultMessage : ParserHostMessage
{
    /// <summary>The file of the result (a parsed document or a page layout), relative to the output folder; null for a ping.</summary>
    public string? ResultFile { get; init; }

    /// <summary>The blobs the parser stored.</summary>
    public IReadOnlyList<ParserHostBlob> Blobs { get; init; } = [];
}

/// <summary>How an operation failed.</summary>
public enum ParserHostErrorKind
{
    /// <summary>It may succeed when tried again.</summary>
    Transient = 0,

    /// <summary>It will fail again: the file or the request is at fault.</summary>
    Permanent = 1,

    /// <summary>It was cancelled.</summary>
    Cancelled = 2,
}

/// <summary>An operation failed without the child failing.</summary>
/// <param name="Kind">How it failed.</param>
/// <param name="Message">Why, for the user.</param>
/// <param name="Code">A stable code, when the failure has one.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ErrorMessage(ParserHostErrorKind Kind, string Message, string? Code = null) : ParserHostMessage;
