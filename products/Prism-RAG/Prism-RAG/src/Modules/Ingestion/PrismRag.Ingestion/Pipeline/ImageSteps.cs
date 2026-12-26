using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Storage;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>
/// The models a parser may call (WP-5.5), resolved by the model gateway in the document's workspace on the background
/// lane: a reference that is not of the form <c>model@instance@provider</c>, or a model that cannot be resolved, fails the
/// parse as permanent.
/// </summary>
/// <param name="resolver">The model gateway.</param>
/// <param name="document">The document, which the use names.</param>
internal sealed class IngestionParserModels(IModelResolver resolver, DocumentId document) : IParserModels
{
    public const string TranscriptionFeature = "ingestion.transcription";

    public const string VisionParsingFeature = "ingestion.vision-parsing";

    public async Task<IChatClient> GetVisionChatClientAsync(string? model, CancellationToken cancellationToken)
    {
        try
        {
            return await resolver.GetChatClientAsync(Reference(model), new ModelUse(VisionParsingFeature, document.ToString()) { Requires = ModelCapabilities.Vision, Lane = ModelLane.Background }, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new PermanentPortException($"The vision model cannot be used: {exception.Message}", exception);
        }
    }

    private static ModelRef? Reference(string? model) =>
        string.IsNullOrWhiteSpace(model) ? null : ModelRef.TryParse(model, out var parsed) ? parsed : throw new PermanentPortException($"'{model}' is not a model reference. Write it as model@instance@provider.");

    public async Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken cancellationToken)
    {
        ModelRef? reference = null;
        if (!string.IsNullOrWhiteSpace(model))
        {
            reference = ModelRef.TryParse(model, out var parsed) ? parsed : throw new PermanentPortException($"'{model}' is not a model reference. Write it as model@instance@provider.");
        }

        try
        {
            return await resolver.GetSpeechToTextAsync(reference, new ModelUse(TranscriptionFeature, document.ToString()) { Lane = ModelLane.Background }, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new PermanentPortException($"The speech-to-text model cannot be used: {exception.Message}", exception);
        }
    }
}

/// <summary>
/// The pages of the file being parsed, rendered by the first page renderer of its format, in the parser host when the
/// renderer asks for it (WP-5.6); the file is read again from its temporary copy for each call.
/// </summary>
/// <param name="renderer">The renderer, as the parser stage runs it.</param>
/// <param name="file">What is known about the file.</param>
/// <param name="path">The temporary copy of the file.</param>
internal sealed class IngestionPageImages(IPageRenderer renderer, SourceFileInfo file, string path) : IPageImages
{
    public async Task<IReadOnlyList<PageImage>> RenderAsync(IReadOnlyList<int> pageIndexes, int dpi, CancellationToken cancellationToken)
    {
        var content = File.OpenRead(path);
        await using (content.ConfigureAwait(false))
        {
            return await renderer.RenderAsync(new PageRenderRequest(file, content, pageIndexes, dpi), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The limits on the images of one ingestion run (FR-ING-013), read from <c>Prism:Rag:Ingestion:Images</c>.</summary>
internal sealed record ImageLimits
{
    public const string Section = "Prism:Rag:Ingestion:Images";

    /// <summary>The images a run keeps.</summary>
    public int MaximumImages { get; init; } = 1024;

    /// <summary>The largest image a run keeps, in bytes.</summary>
    public long MaximumImageBytes { get; init; } = 32L * 1024 * 1024;

    /// <summary>The bytes of all the images a run keeps.</summary>
    public long MaximumRunBytes { get; init; } = 1024L * 1024 * 1024;
}

/// <summary>
/// The images of a parsed document, after the parser stored them (FR-PARSE-031, FR-ING-013): an image stored twice under
/// the same key is kept once, its figures pointing at the one kept; an image over the size limit, or beyond the count or the
/// total of the run, is removed with its blob, and its figure becomes a paragraph of its caption and text, or goes when it
/// has none. One warning says how many were skipped and why. The blocks are numbered again, in their order.
/// </summary>
/// <param name="blobs">Where the images are.</param>
/// <param name="limits">The limits.</param>
internal sealed class ImageAssetStore(IBlobStore blobs, ImageLimits limits)
{
    public const string ImagesSkipped = "parse.images-skipped";

    public async Task<ParsedDocument> ApplyAsync(ParsedDocument parsed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        if (parsed.Images.Count == 0)
        {
            return parsed;
        }

        var kept = new List<ImageAsset>();
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        var alias = new Dictionary<string, string?>(StringComparer.Ordinal);
        int tooLarge = 0, beyondCount = 0, beyondTotal = 0;
        long total = 0;
        foreach (var image in parsed.Images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (byKey.TryGetValue(image.Key.ToString(), out var first))
            {
                alias[image.Id] = first;
                continue;
            }

            var length = (await blobs.HeadAsync(image.Key, cancellationToken).ConfigureAwait(false))?.Length ?? 0;
            var refusal = length > limits.MaximumImageBytes ? 1 : kept.Count >= limits.MaximumImages ? 2 : total + length > limits.MaximumRunBytes ? 3 : 0;
            if (refusal != 0)
            {
                _ = refusal == 1 ? tooLarge++ : refusal == 2 ? beyondCount++ : beyondTotal++;
                alias[image.Id] = null;
                byKey[image.Key.ToString()] = image.Id;
                await blobs.DeleteAsync(image.Key, cancellationToken).ConfigureAwait(false);
                continue;
            }

            total += length;
            kept.Add(image);
            byKey[image.Key.ToString()] = image.Id;
            alias[image.Id] = image.Id;
        }

        // A duplicate of a skipped image is skipped with it.
        foreach (var (id, target) in alias.ToList())
        {
            if (target is not null && alias.TryGetValue(target, out var resolved) && resolved is null)
            {
                alias[id] = null;
            }
        }

        if (kept.Count == parsed.Images.Count)
        {
            return parsed;
        }

        var blocks = new List<Block>();
        foreach (var block in parsed.Blocks)
        {
            if (block is FigureBlock figure && alias.TryGetValue(figure.ImageId, out var target))
            {
                if (target is not null)
                {
                    blocks.Add(figure with { ImageId = target, Order = blocks.Count });
                }
                else if (string.Join("\n", new[] { figure.Caption, figure.OcrText }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } text)
                {
                    blocks.Add(new ParagraphBlock(text) { Order = blocks.Count, Position = figure.Position });
                }

                continue;
            }

            blocks.Add(block with { Order = blocks.Count });
        }

        var skipped = tooLarge + beyondCount + beyondTotal;
        var warnings = parsed.Warnings.ToList();
        if (skipped > 0)
        {
            var reasons = new List<string>();
            if (tooLarge > 0)
            {
                reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{tooLarge} larger than {limits.MaximumImageBytes} bytes"));
            }

            if (beyondCount > 0)
            {
                reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{beyondCount} beyond {limits.MaximumImages} images"));
            }

            if (beyondTotal > 0)
            {
                reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{beyondTotal} beyond {limits.MaximumRunBytes} bytes in all"));
            }

            warnings.Add(new StageWarning(ImagesSkipped, string.Create(CultureInfo.InvariantCulture, $"{skipped} of {parsed.Images.Count} images were skipped: {string.Join(", ", reasons)}.")));
        }

        return parsed with { Blocks = blocks, Images = kept, Warnings = warnings };
    }
}

/// <summary>The shared vision setting of a parser node (FR-PARSE-030): <c>vision.enabled</c>, <c>model</c>, <c>prompt</c> and <c>tables</c>.</summary>
internal sealed record VisionOptions(bool Enabled, string? Model, string Prompt, bool Tables)
{
    public const string DefaultPrompt =
        "Describe this image for someone searching a document collection who cannot see it. Say what it shows, transcribe any text, numbers and labels in it, and give the trend or relation a chart or diagram shows. Answer in the language of the text in the image, in plain prose.";

    public const string DefaultTablePrompt =
        "Describe this table for someone searching a document collection: what it compares, its columns, and what its figures show. Answer in plain prose.";

    public static VisionOptions Off { get; } = new(false, null, DefaultPrompt, false);

    public static VisionOptions From(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("vision", out var vision) || vision.ValueKind != JsonValueKind.Object)
        {
            return Off;
        }

        string? Text(string name) => vision.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
        bool Flag(string name) => vision.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        return new VisionOptions(Flag("enabled"), Text("model"), Text("prompt") ?? DefaultPrompt, Flag("tables"));
    }
}

/// <summary>
/// Vision enhancement (design document 05, section 7; FR-PARSE-030): a post-parse step that has the vision model describe
/// each figure, and each table when <c>tables</c> is on, and writes the description on the block, where it joins the chunk
/// text. A description is cached under the document by the image's (or table's) hash, the prompt's hash and the model, so
/// that a second run asks the model nothing. A model that fails leaves its block as it was, with one warning for the run.
/// </summary>
/// <param name="resolver">The model gateway.</param>
/// <param name="blobs">Where the images and the cache are.</param>
internal sealed class VisionEnhancementStep(IModelResolver resolver, IBlobStore blobs)
{
    public const string Feature = "ingestion.vision";

    public const string VisionFailed = "parse.vision-failed";

    public async Task<ParsedDocument> EnhanceAsync(ParsedDocument parsed, VisionOptions settings, WorkspaceId workspace, DocumentId document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || !parsed.Blocks.Any(block => block is FigureBlock || (settings.Tables && block is TableBlock)))
        {
            return parsed;
        }

        ModelRef? model = null;
        if (settings.Model is { } named)
        {
            model = ModelRef.TryParse(named, out var reference) ? reference : throw new PermanentPortException($"'{named}' is not a model reference. Write it as model@instance@provider.");
        }

        var use = new ModelUse(Feature, document.ToString()) { Requires = ModelCapabilities.Vision, Lane = ModelLane.Background };
        var modelKey = model?.ToString() ?? "default";
        IChatClient? client = null;
        var failures = new List<string>();
        var images = parsed.Images.ToDictionary(image => image.Id, StringComparer.Ordinal);
        var blocks = new List<Block>(parsed.Blocks.Count);
        foreach (var block in parsed.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                switch (block)
                {
                    case FigureBlock figure when images.TryGetValue(figure.ImageId, out var image):
                        var bytes = await ReadAsync(image.Key, cancellationToken).ConfigureAwait(false);
                        var description = await DescribeAsync(Hash(bytes), settings.Prompt, () => [new TextContent(settings.Prompt), new DataContent(bytes, image.MediaType)]).ConfigureAwait(false);
                        blocks.Add(figure with { Description = description });
                        continue;
                    case TableBlock table when settings.Tables:
                        var prompt = settings.Prompt == VisionOptions.DefaultPrompt ? VisionOptions.DefaultTablePrompt : settings.Prompt;
                        var tableDescription = await DescribeAsync(Hash(Encoding.UTF8.GetBytes(table.Html)), prompt, () => [new TextContent(prompt + "\n\n" + table.Html)]).ConfigureAwait(false);
                        blocks.Add(table with { Description = tableDescription });
                        continue;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(exception.Message);
            }

            blocks.Add(block);
        }

        var warnings = parsed.Warnings.ToList();
        if (failures.Count > 0)
        {
            warnings.Add(new StageWarning(VisionFailed, string.Create(CultureInfo.InvariantCulture, $"The vision model could not describe {failures.Count} block{(failures.Count == 1 ? string.Empty : "s")}, which are kept without a description: {failures[0]}")));
        }

        return parsed with { Blocks = blocks, Warnings = warnings };

        async Task<string?> DescribeAsync(string contentHash, string prompt, Func<IList<AIContent>> content)
        {
            var key = BlobKey.StageResult(workspace, document, "vision", Hash(Encoding.UTF8.GetBytes($"{contentHash}\n{Hash(Encoding.UTF8.GetBytes(prompt))}\n{modelKey}")), "description.txt");
            if (await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is not null)
            {
                return Encoding.UTF8.GetString(await ReadAsync(key, cancellationToken).ConfigureAwait(false));
            }

            client ??= await resolver.GetChatClientAsync(model, use, cancellationToken).ConfigureAwait(false);
            var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, content())], cancellationToken: cancellationToken).ConfigureAwait(false);
            var text = response.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                throw new InvalidOperationException("The vision model gave an empty description.");
            }

            using var stored = new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false);
            await blobs.PutAsync(key, stored, new BlobPutOptions { ContentType = "text/plain; charset=utf-8" }, cancellationToken).ConfigureAwait(false);
            return text;
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private async Task<byte[]> ReadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        var stream = await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            return copy.ToArray();
        }
    }
}
