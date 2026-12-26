using PrismRag.Abstractions.Models;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Models.Contracts;

namespace PrismRag.Api.OpenAICompat;

/// <summary>
/// <c>POST /openai/v1/embeddings</c> (FR-API-010): the vectors of the texts given, from an embedding model of the
/// workspace (<c>model@instance@provider</c>) through the model gateway, which meters the call under the caller. The
/// vectors come in the order of the texts, as floats or, with <c>encoding_format: "base64"</c>, as the little-endian
/// bytes of their floats, as the official clients ask for by default.
/// </summary>
internal static class EmbeddingsEndpoint
{
    /// <summary>The feature the gateway meters these calls under.</summary>
    public const string Feature = "openai.embeddings";

    /// <summary>The most texts one request embeds, as OpenAI allows.</summary>
    public const int MaximumInputs = 2048;

    public static async Task<IResult> HandleAsync(HttpContext context, IPlatformModelResolver models, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(models);
        if (await ChatCompletionsEndpoint.ReadBodyAsync(context.Request, cancellationToken).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body)
        {
            return OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, "The body is a JSON object.");
        }

        if (ModelTargetResolver.Resolve(OpenAIJson.Text(body, "model")) is not { Kind: ModelTargetKind.Model } target)
        {
            return OpenAIErrorWriter.Write(StatusCodes.Status404NotFound, $"The model '{OpenAIJson.Text(body, "model")}' does not exist or you do not have access to it. An embedding model is model@instance@provider; GET /openai/v1/models lists yours.", "model_not_found", "model");
        }

        var inputs = Inputs(body);
        if (inputs is null)
        {
            return OpenAIChatRequest.Invalid($"The input is a text, or an array of up to {MaximumInputs} texts, none of them empty.", "input");
        }

        var encoding = OpenAIJson.Text(body, "encoding_format") ?? "float";
        if (encoding is not ("float" or "base64"))
        {
            return OpenAIChatRequest.Invalid("The encoding format is float or base64.", "encoding_format");
        }

        IEmbeddingGenerator<string, Embedding<float>> generator;
        try
        {
            generator = await models.GetEmbeddingGeneratorAsync(target.Model, new ModelUse(Feature), cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return RawChatRequest.Unresolved(target, failure.Error);
        }

        GeneratedEmbeddings<Embedding<float>> generated;
        using (generator)
        {
            try
            {
                generated = await generator.GenerateAsync(inputs, new EmbeddingGenerationOptions { Dimensions = OpenAIJson.Integer(body, "dimensions") }, cancellationToken).ConfigureAwait(false);
            }
            catch (PortException failure)
            {
                return OpenAIErrorWriter.Write(ModelErrors.From(failure));
            }
        }

        var data = new JsonArray();
        for (var index = 0; index < generated.Count; index++)
        {
            var vector = generated[index].Vector;
            data.Add(new JsonObject
            {
                ["object"] = "embedding",
                ["index"] = index,
                ["embedding"] = encoding == "base64" ? Convert.ToBase64String(MemoryMarshal.AsBytes(vector.Span)) : new JsonArray([.. vector.ToArray().Select(value => (JsonNode)value)]),
            });
        }

        var tokens = generated.Usage?.InputTokenCount ?? 0;
        return Results.Json(new JsonObject
        {
            ["object"] = "list",
            ["data"] = data,
            ["model"] = target.Name,
            ["usage"] = new JsonObject { ["prompt_tokens"] = tokens, ["total_tokens"] = generated.Usage?.TotalTokenCount ?? tokens },
        });
    }

    // The texts to embed, or null when the input is none, empty, too many, or not text.
    private static List<string>? Inputs(JsonElement body)
    {
        if (!body.TryGetProperty("input", out var input))
        {
            return null;
        }

        List<string> texts = input.ValueKind switch
        {
            JsonValueKind.String => [input.GetString()!],
            JsonValueKind.Array when input.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) => [.. input.EnumerateArray().Select(item => item.GetString()!)],
            _ => [],
        };
        return texts.Count is > 0 and <= MaximumInputs && texts.All(text => text.Length > 0) ? texts : null;
    }
}
