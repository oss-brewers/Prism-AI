using System.ClientModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenAI;
using OpenAI.Audio;
using PrismRag.Abstractions.Models;

namespace PrismRag.Plugins.Models.OpenAI.Common;

/// <summary>What the OpenAI plugins share for an instance's models: the listing, the connection check, and capabilities read from a model's name.</summary>
public static class OpenAIModels
{
    /// <summary>The models the instance lists at <c>/models</c>, with what their names say they can do.</summary>
    public static async Task<IReadOnlyList<ModelDescriptor>> ListAsync(OpenAIClient client, Func<string, ModelCapabilities> capabilities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(capabilities);
        try
        {
            var listed = await client.GetOpenAIModelClient().GetModelsAsync(cancellationToken).ConfigureAwait(false);
            return [.. listed.Value.Select(model => new ModelDescriptor(model.Id, capabilities(model.Id))).OrderBy(model => model.Name, StringComparer.Ordinal)];
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    /// <summary>Checks the instance with the cheapest call it has, the listing of its models.</summary>
    public static async Task<ConnectionCheck> CheckAsync(OpenAIClient client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await client.GetOpenAIModelClient().GetModelsAsync(cancellationToken).ConfigureAwait(false);
            return ConnectionCheck.Success(Stopwatch.GetElapsedTime(started));
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            return ConnectionCheck.Failure(mapped.Message);
        }
    }

    /// <summary>
    /// What a model's name says it can do, for a listing that says nothing else: an embedding model, a transcriber or a
    /// synthesiser by its name, otherwise nothing, so that a model is never claimed to chat that may not.
    /// </summary>
    public static ModelCapabilities FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Contains("embed", StringComparison.OrdinalIgnoreCase) ? ModelCapabilities.Embedding
            : name.Contains("whisper", StringComparison.OrdinalIgnoreCase) || name.Contains("transcribe", StringComparison.OrdinalIgnoreCase) ? ModelCapabilities.SpeechToText
            : name.Contains("tts", StringComparison.OrdinalIgnoreCase) ? ModelCapabilities.TextToSpeech
            : ModelCapabilities.None;
    }

    /// <summary>Reads a catalogue of known models: a JSON array of name, capabilities, context window, output, width, widths and tokenizer.</summary>
    public static IReadOnlyList<ModelDescriptor> ReadPresets(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var entries = JsonSerializer.Deserialize(json, PresetJson.Default.ListPresetEntry) ?? [];
        return [.. entries.Select(entry => new ModelDescriptor(
            entry.Name,
            ModelCapabilitiesExtensions.Parse(string.Join(',', entry.Capabilities)),
            entry.ContextWindow,
            entry.MaxOutputTokens,
            entry.Dimensions,
            entry.SelectableDimensions,
            entry.Tokenizer))];
    }
}

/// <summary>One model of a preset catalogue, as the JSON holds it.</summary>
internal sealed record PresetEntry(
    string Name,
    IReadOnlyList<string> Capabilities,
    int? ContextWindow = null,
    int? MaxOutputTokens = null,
    int? Dimensions = null,
    IReadOnlyList<int>? SelectableDimensions = null,
    string? Tokenizer = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<PresetEntry>))]
internal sealed partial class PresetJson : JsonSerializerContext;

/// <summary>Transcribes through the OpenAI audio endpoint.</summary>
public sealed class OpenAISpeechToText(AudioClient client) : ISpeechToText
{
    /// <inheritdoc />
    public async Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        var request = new AudioTranscriptionOptions
        {
            Language = options?.Language,
            Prompt = options?.Prompt,
            ResponseFormat = AudioTranscriptionFormat.Verbose,
            TimestampGranularities = AudioTimestampGranularities.Segment,
        };
        try
        {
            var result = (await client.TranscribeAudioAsync(audio, FileNameOf(options?.MediaType), request, cancellationToken).ConfigureAwait(false)).Value;
            return new Transcript(
                result.Text,
                result.Language,
                result.Duration,
                [.. result.Segments.Select(segment => new TranscriptSegment(segment.StartTime, segment.EndTime, segment.Text))]);
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    // The endpoint reads the format from the file's name.
    private static string FileNameOf(string? mediaType) => mediaType switch
    {
        "audio/wav" or "audio/x-wav" => "audio.wav",
        "audio/mp4" or "audio/m4a" => "audio.m4a",
        "audio/ogg" => "audio.ogg",
        "audio/webm" => "audio.webm",
        "audio/flac" => "audio.flac",
        _ => "audio.mp3",
    };
}

/// <summary>Synthesises speech through the OpenAI audio endpoint; the answer comes in one piece.</summary>
public sealed class OpenAITextToSpeech(AudioClient client) : ITextToSpeech
{
    /// <summary>The voice when none is asked for.</summary>
    public const string DefaultVoice = "alloy";

    /// <inheritdoc />
    public async IAsyncEnumerable<AudioChunk> SynthesizeAsync(string text, SpeechOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var (format, mediaType) = (options?.MediaType) switch
        {
            "audio/wav" => (GeneratedSpeechFormat.Wav, "audio/wav"),
            "audio/opus" => (GeneratedSpeechFormat.Opus, "audio/opus"),
            "audio/aac" => (GeneratedSpeechFormat.Aac, "audio/aac"),
            "audio/flac" => (GeneratedSpeechFormat.Flac, "audio/flac"),
            _ => (GeneratedSpeechFormat.Mp3, "audio/mpeg"),
        };
        ClientResult<BinaryData> result;
        try
        {
            result = await client.GenerateSpeechAsync(text, new GeneratedSpeechVoice(options?.Voice ?? DefaultVoice), new SpeechGenerationOptions { ResponseFormat = format, SpeedRatio = (float)(options?.Speed ?? 1.0) }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }

        yield return new AudioChunk(result.Value.ToMemory(), mediaType);
    }
}
