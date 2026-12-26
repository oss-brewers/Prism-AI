using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Api;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Models.Endpoints;

/// <summary>
/// Speech through the model gateway (FR-CHAT-016): a recording sent as the request's body is transcribed by the
/// speech-to-text model named, or the workspace's default; a text is read aloud by the text-to-speech model, its audio
/// streamed to the caller as the model produces it, so that playback starts before the synthesis completes. Both are
/// metered as any model call is. Every member who may chat may use them.
/// </summary>
internal sealed class SpeechEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to use speech.</summary>
    public const string ChatScope = "chat:use";

    /// <summary>The largest recording, 25 MiB.</summary>
    public const long MaximumRecordingBytes = 25L * 1024 * 1024;

    /// <summary>The longest text read aloud.</summary>
    public const int MaximumTextLength = 4096;

    /// <summary>The feature a transcription is metered under.</summary>
    public const string TranscriptionFeature = "speech.transcription";

    /// <summary>The feature a synthesis is metered under.</summary>
    public const string SynthesisFeature = "speech.synthesis";

    private static readonly string[] _recordings = ["audio/webm", "audio/ogg", "audio/mpeg", "audio/mp4", "audio/wav", "audio/x-wav", "application/octet-stream"];

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var speech = endpoints.MapApiGroup("speech", "Models").Protected();
        speech.MapPost("/transcriptions", TranscribeAsync).WithName("TranscribeSpeech").Produces<TranscriptionResponse>()
            .RequirePermission(Permission.Read, ChatScope).WithStreamedBody(_ => MaximumRecordingBytes, _recordings);
        speech.MapPost("/synthesis", SynthesizeAsync).WithName("SynthesizeSpeech").Produces<Stream>(StatusCodes.Status200OK, "audio/mpeg", "audio/wav", "audio/ogg")
            .RequirePermission(Permission.Read, ChatScope);
    }

    private static async Task<IResult> TranscribeAsync(HttpContext context, IPlatformModelResolver models, string? model = null, string? language = null)
    {
        var reference = Reference(model);
        if (reference.IsFailure)
        {
            return reference.Error.ToProblem();
        }

        try
        {
            var transcriber = await models.GetSpeechToTextAsync(reference.Value, new ModelUse(TranscriptionFeature) { Lane = ModelLane.Interactive }, context.RequestAborted).ConfigureAwait(false);
            var transcript = await transcriber.TranscribeAsync(context.Request.Body, new TranscriptionOptions { Language = language, MediaType = context.Request.ContentType }, context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new TranscriptionResponse(transcript.Text, transcript.Language, transcript.Duration?.TotalSeconds));
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error.ToProblem();
        }
        catch (PortException failure)
        {
            return ModelErrors.From(failure).ToProblem();
        }
    }

    private static async Task<IResult> SynthesizeAsync(SpeechSynthesisRequest request, HttpContext context, IPlatformModelResolver models)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > MaximumTextLength)
        {
            return new ValidationError([new("text", $"Give 1 to {MaximumTextLength} characters to read aloud.")], ModelsErrorCodes.ReferenceInvalid).ToProblem();
        }

        var reference = Reference(request.Model);
        if (reference.IsFailure)
        {
            return reference.Error.ToProblem();
        }

        ITextToSpeech speaker;
        IAsyncEnumerator<AudioChunk> chunks;
        try
        {
            speaker = await models.GetTextToSpeechAsync(reference.Value, new ModelUse(SynthesisFeature) { Lane = ModelLane.Interactive }, context.RequestAborted).ConfigureAwait(false);
            chunks = speaker.SynthesizeAsync(request.Text, new SpeechOptions { Voice = request.Voice, Language = request.Language, MediaType = request.MediaType }, context.RequestAborted).GetAsyncEnumerator(context.RequestAborted);

            // The first chunk decides the type of the stream, and a model that fails at once answers with a problem.
            if (!await chunks.MoveNextAsync().ConfigureAwait(false))
            {
                await chunks.DisposeAsync().ConfigureAwait(false);
                return Error.DependencyFailed(ModelsErrorCodes.CapabilityMissing, "The model read nothing aloud.").ToProblem();
            }
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error.ToProblem();
        }
        catch (PortException failure)
        {
            return ModelErrors.From(failure).ToProblem();
        }

        return new AudioStream(chunks);
    }

    // The model named, null for the workspace's default, or why the name is not one.
    private static Result<ModelRef?> Reference(string? model) =>
        string.IsNullOrWhiteSpace(model) ? Result.Success<ModelRef?>(null)
        : ModelRef.TryParse(model, out var reference) ? Result.Success<ModelRef?>(reference)
        : new ValidationError([new("model", "Write the model as model@instance@provider, such as tts-1@main@openai.")], ModelsErrorCodes.ReferenceInvalid);

    // The audio as the model produces it: each chunk written and flushed as it comes.
    private sealed class AudioStream(IAsyncEnumerator<AudioChunk> chunks) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            await using (chunks.ConfigureAwait(false))
            {
                httpContext.Response.ContentType = chunks.Current.MediaType;
                httpContext.Response.Headers.CacheControl = "no-store";
                do
                {
                    await httpContext.Response.Body.WriteAsync(chunks.Current.Data, httpContext.RequestAborted).ConfigureAwait(false);
                    await httpContext.Response.Body.FlushAsync(httpContext.RequestAborted).ConfigureAwait(false);
                }
                while (await chunks.MoveNextAsync().ConfigureAwait(false));
            }
        }
    }
}
