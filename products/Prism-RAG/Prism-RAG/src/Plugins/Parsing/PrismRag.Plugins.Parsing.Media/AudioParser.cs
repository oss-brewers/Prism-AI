using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;

namespace PrismRag.Plugins.Parsing.Media;

/// <summary>
/// Audio (design document 05, section 7; FR-PARSE-027): transcribed by the speech-to-text model the parser stage hands over
/// (setting <c>speechModel</c>, or the workspace's default), each timed part of the transcript a <see cref="MediaSegmentBlock"/>;
/// a model that gives no times gives one segment for the whole of what it heard. A WAV recording longer than
/// <c>maximumSegmentSeconds</c> is cut where it is quietest near each limit, and the times of each piece are moved on by
/// where it starts. Other formats are sent whole, up to <see cref="MaximumUploadBytes"/>.
/// </summary>
public sealed class AudioParser(IHttpClientFactory? clients = null, MediaParsingOptions? options = null) : IDocumentParser
{
    /// <summary>The largest recording the parser reads.</summary>
    public const long MaximumBytes = 512L * 1024 * 1024;

    /// <summary>The largest file sent to the model in one piece: the limit of the common speech-to-text services.</summary>
    public const long MaximumUploadBytes = 25L * 1024 * 1024;

    /// <summary>The longest piece, by default, in seconds.</summary>
    public const int DefaultSegmentSeconds = 600;

    private const string Stage = "parse";

    // How far before a limit the quietest moment is looked for, and how long a moment is.
    private static readonly TimeSpan _search = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _frame = TimeSpan.FromMilliseconds(100);

    private static readonly Dictionary<string, string> _mediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wav"] = "audio/wav",
        ["mp3"] = "audio/mpeg",
        ["aac"] = "audio/aac",
        ["flac"] = "audio/flac",
        ["ogg"] = "audio/ogg",
        ["m4a"] = "audio/mp4",
    };

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "media.audio",
        DisplayName = "Audio",
        Version = "1.0",
        Formats = ["wav", "mp3", "aac", "flac", "ogg", "m4a"],
        RequiredModels = ModelCapabilities.SpeechToText,
        OptionsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "speechModel":{"type":"string","description":"The speech-to-text model, as model@instance@provider; the workspace's default when not set"},
              "language":{"type":"string"},
              "prompt":{"type":"string","description":"Words the model should expect, such as names"},
              "maximumSegmentSeconds":{"type":"integer","minimum":30,"maximum":3600,"default":600}
            }}
            """),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _mediaTypes.ContainsKey(file.Extension) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        // The plugin's own transcription service when one is configured (C2.2); the host's document models otherwise.
        var own = clients is not null && options?.TranscriptionEndpoint is not null ? new HttpSpeechToText(clients, options) : null;
        var models = own is null ? request.Models ?? throw new PermanentPortException("Audio is transcribed by a speech-to-text model, which the parser stage gives the parser; none was given.") : null;
        var settings = request.Options.Settings is { ValueKind: JsonValueKind.Object } given ? given : default;
        string? Setting(string name) => settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var limit = TimeSpan.FromSeconds(settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("maximumSegmentSeconds", out var seconds) && seconds.TryGetInt32(out var configured) ? configured : DefaultSegmentSeconds);

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        var extension = string.Concat(request.File.Extension.Select(char.ToLowerInvariant));
        var mediaType = _mediaTypes.GetValueOrDefault(extension, "application/octet-stream");
        IReadOnlyList<(TimeSpan Start, byte[] Audio, TimeSpan? Length)> pieces;
        if (extension == "wav")
        {
            var wave = WaveAudio.Read(bytes);
            pieces = [.. wave.Split(limit, _search, _frame).Select(piece => (piece.Start, piece.Encode(), (TimeSpan?)piece.Duration))];
        }
        else if (bytes.Length > MaximumUploadBytes)
        {
            throw new PermanentPortException(string.Create(CultureInfo.InvariantCulture, $"The recording has {bytes.Length} bytes; a .{extension} file is sent to the model whole, up to {MaximumUploadBytes}. Convert it to WAV, which is cut into pieces, or split it."));
        }
        else
        {
            pieces = [(TimeSpan.Zero, bytes, null)];
        }

        progress.Report(new StageProgress(Stage, 0.05, string.Create(CultureInfo.InvariantCulture, $"{pieces.Count} piece{(pieces.Count == 1 ? string.Empty : "s")} to transcribe")));
        var speech = own ?? await models!.GetSpeechToTextAsync(Setting("speechModel"), cancellationToken).ConfigureAwait(false);
        var blocks = new List<Block>();
        string? language = null;
        for (var index = 0; index < pieces.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (start, audio, length) = pieces[index];
            Transcript transcript;
            using (var content = new MemoryStream(audio, writable: false))
            {
                transcript = await speech.TranscribeAsync(
                    content,
                    new TranscriptionOptions { Language = Setting("language") ?? request.Options.Language, MediaType = mediaType, Prompt = Setting("prompt") },
                    cancellationToken).ConfigureAwait(false);
            }

            language ??= transcript.Language;
            if (transcript.Segments is { Count: > 0 } segments)
            {
                foreach (var segment in segments.Where(segment => !string.IsNullOrWhiteSpace(segment.Text)))
                {
                    blocks.Add(new MediaSegmentBlock(start + segment.Start, start + segment.End, segment.Speaker, segment.Text.Trim()) { Order = blocks.Count });
                }
            }
            else if (!string.IsNullOrWhiteSpace(transcript.Text))
            {
                blocks.Add(new MediaSegmentBlock(start, start + (transcript.Duration ?? length ?? TimeSpan.Zero), null, transcript.Text.Trim()) { Order = blocks.Count });
            }

            progress.Report(new StageProgress(Stage, 0.05 + (0.95 * (index + 1) / pieces.Count), string.Create(CultureInfo.InvariantCulture, $"Piece {index + 1} of {pieces.Count}")));
        }

        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = extension, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, Language = language },
            Blocks = blocks,
        };
    }
}

/// <summary>
/// A PCM WAV recording: its format and samples, cut into pieces of at most a given length where it is quietest near each
/// limit, so that a cut falls in a pause rather than in a word.
/// </summary>
internal sealed class WaveAudio
{
    private readonly byte[] _format;
    private readonly ReadOnlyMemory<byte> _data;

    private WaveAudio(byte[] format, ReadOnlyMemory<byte> data, int channels, int sampleRate, int bitsPerSample)
    {
        _format = format;
        _data = data;
        Channels = channels;
        SampleRate = sampleRate;
        BitsPerSample = bitsPerSample;
    }

    public int Channels { get; }

    public int SampleRate { get; }

    public int BitsPerSample { get; }

    public int BlockAlign => Channels * BitsPerSample / 8;

    public TimeSpan Duration => TimeSpan.FromSeconds((double)(_data.Length / BlockAlign) / SampleRate);

    /// <summary>Reads a RIFF WAVE file of 8- or 16-bit PCM.</summary>
    /// <exception cref="PermanentPortException">The file is not such a file.</exception>
    public static WaveAudio Read(byte[] bytes)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new PermanentPortException("The file is not a WAV recording: it does not start with a RIFF WAVE header.");
        }

        byte[]? format = null;
        ReadOnlyMemory<byte>? data = null;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var id = bytes.AsSpan(at, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4)), (uint)(bytes.Length - at - 8));
            if (id.SequenceEqual("fmt "u8))
            {
                format = bytes.AsSpan(at + 8, size).ToArray();
            }
            else if (id.SequenceEqual("data"u8))
            {
                data = bytes.AsMemory(at + 8, size);
            }

            at += 8 + size + (size & 1);
        }

        if (format is not { Length: >= 16 } || data is null)
        {
            throw new PermanentPortException("The WAV recording has no format or no data.");
        }

        var encoding = BinaryPrimitives.ReadUInt16LittleEndian(format);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(2));
        var rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(4));
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(14));
        if (encoding != 1 || bits is not (8 or 16) || channels == 0 || rate <= 0)
        {
            throw new PermanentPortException("Only WAV recordings of 8- or 16-bit PCM are cut into pieces; convert this one, or upload it in another format.");
        }

        return new WaveAudio(format, data.Value, channels, rate, bits);
    }

    /// <summary>The pieces, each at most <paramref name="limit"/> long, cut at the quietest frame within <paramref name="search"/> before each limit.</summary>
    public IReadOnlyList<WavePiece> Split(TimeSpan limit, TimeSpan search, TimeSpan frame)
    {
        var frames = _data.Length / BlockAlign;
        var limitFrames = Math.Max(1, (long)(limit.TotalSeconds * SampleRate));
        var searchFrames = (long)(search.TotalSeconds * SampleRate);
        var window = Math.Max(1, (long)(frame.TotalSeconds * SampleRate));
        var pieces = new List<WavePiece>();
        long start = 0;
        while (start < frames)
        {
            var end = frames - start <= limitFrames ? frames : Quietest(start + Math.Max(window, limitFrames - searchFrames), start + limitFrames, window);
            pieces.Add(new WavePiece(this, start, end - start));
            start = end;
        }

        return pieces;
    }

    internal byte[] Encode(long startFrame, long frameCount)
    {
        var data = _data.Span.Slice((int)(startFrame * BlockAlign), (int)(frameCount * BlockAlign));
        var bytes = new byte[12 + 8 + _format.Length + 8 + data.Length];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        "WAVE"u8.CopyTo(bytes.AsSpan(8));
        "fmt "u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)_format.Length);
        _format.CopyTo(bytes.AsSpan(20));
        var at = 20 + _format.Length;
        "data"u8.CopyTo(bytes.AsSpan(at));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 4), (uint)data.Length);
        data.CopyTo(bytes.AsSpan(at + 8));
        return bytes;
    }

    // The start of the quietest window of frames between two frames, by the mean square of its samples.
    private long Quietest(long from, long to, long window)
    {
        var best = to;
        var quietest = double.MaxValue;
        for (var at = from; at + window <= to; at += window)
        {
            var energy = Energy(at, window);
            if (energy < quietest)
            {
                quietest = energy;
                best = at;
            }
        }

        return best;
    }

    private double Energy(long startFrame, long frameCount)
    {
        var span = _data.Span.Slice((int)(startFrame * BlockAlign), (int)(frameCount * BlockAlign));
        double sum = 0;
        if (BitsPerSample == 16)
        {
            for (var at = 0; at + 1 < span.Length; at += 2)
            {
                double sample = BinaryPrimitives.ReadInt16LittleEndian(span[at..]);
                sum += sample * sample;
            }

            return sum / (span.Length / 2);
        }

        foreach (var value in span)
        {
            double sample = value - 128;
            sum += sample * sample;
        }

        return sum / span.Length;
    }
}

/// <summary>A piece of a recording: where it starts, how long it is, and its bytes as a WAV file of its own.</summary>
internal sealed record WavePiece(WaveAudio Audio, long StartFrame, long FrameCount)
{
    public TimeSpan Start => TimeSpan.FromSeconds((double)StartFrame / Audio.SampleRate);

    public TimeSpan Duration => TimeSpan.FromSeconds((double)FrameCount / Audio.SampleRate);

    public byte[] Encode() => Audio.Encode(StartFrame, FrameCount);
}
