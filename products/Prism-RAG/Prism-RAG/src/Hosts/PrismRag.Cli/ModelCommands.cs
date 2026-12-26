using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Cli;

/// <summary>
/// <c>model chat</c>, <c>embed</c>, <c>rerank</c>, <c>transcribe</c> and <c>speak</c>: the playground from the terminal
/// (FR-MOD-018), for the owners and admins of the current workspace. A call is metered like any other, under the feature
/// <c>playground</c>.
/// </summary>
internal static class ModelCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var model = new Command("model", "Try a model of the current workspace: send it a prompt, texts to embed or rank, audio to transcribe, or text to speak.");
        model.Add(Chat(environment));
        model.Add(Embed(environment));
        model.Add(Rerank(environment));
        model.Add(Transcribe(environment));
        model.Add(Speak(environment));
        return model;
    }

    private static Option<string?> ModelOption(string capability) => new("--model", "-m")
    {
        Description = $"The model, as model@instance@provider; the workspace's default {capability} model when not given.",
    };

    // The model named, or the workspace's default for the capability.
    private static Task<string> ModelOrDefaultAsync(ConnectedClient connected, CommandContext context, string? named, string capability, CancellationToken cancellationToken) =>
        ModelOrDefaultAsync(connected.Client, context, named, capability, cancellationToken);

    private static async Task<string> ModelOrDefaultAsync(PrismRag.Client.PrismRagClient client, CommandContext context, string? named, string capability, CancellationToken cancellationToken)
    {
        if (named is { Length: > 0 })
        {
            return named;
        }

        var defaults = await client.V1.DefaultModels.GetAsync(cancellationToken: cancellationToken) ?? [];
        return defaults.FirstOrDefault(item => item.Capability == capability)?.Model is { Length: > 0 } chosen
            ? chosen
            : throw new CliException($"The workspace has no default {capability} model. Name one with --model, or choose a default: prism-rag provider default set {capability} model@instance@provider{context.ProfileArgument}", CliExitCodes.Usage);
    }

    // The words given, or standard input when none are, or a prompt when a person is there.
    private static async Task<string> PromptOfAsync(CommandContext context, string[]? words, CancellationToken cancellationToken)
    {
        if (words is { Length: > 0 })
        {
            return string.Join(' ', words);
        }

        if (context.Environment.Interactive)
        {
            return context.Output.Ask("Prompt");
        }

        return (await context.Environment.In.ReadToEndAsync(cancellationToken)).Trim() is { Length: > 0 } read ? read : throw new CliException("Give a prompt, or pass one on standard input.", CliExitCodes.Usage);
    }

    private static string UsageLine(JsonElement usage) => usage.ValueKind != JsonValueKind.Object ? "no usage reported" : string.Create(
        CultureInfo.InvariantCulture,
        $"{usage.GetProperty("inputTokens").GetInt64()} tokens in, {usage.GetProperty("outputTokens").GetInt64()} out, {usage.GetProperty("durationMilliseconds").GetDouble() / 1000:0.0} s");

    private static Command Chat(CliEnvironment environment)
    {
        var model = ModelOption("chat");
        var words = new Argument<string[]>("prompt") { Description = "What to ask; standard input when not given.", Arity = ArgumentArity.ZeroOrMore };
        var system = new Option<string?>("--system") { Description = "Instructions that come before the prompt." };
        var maxOutput = new Option<int?>("--max-output-tokens") { Description = "The most tokens the answer may have." };
        var command = new Command("chat", "Send a prompt to a model and print its answer as it arrives, then what it used.") { model, words, system, maxOutput };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var prompt = await PromptOfAsync(context, context.Parsed.GetValue(words), cancellationToken);
            using var connected = context.Connect(profile);
            var reference = await ModelOrDefaultAsync(connected, context, context.Parsed.GetValue(model), "chat", cancellationToken);
            var request = new PlaygroundChatRequest { Model = reference, Prompt = prompt, System = context.Parsed.GetValue(system), MaxOutputTokens = context.Parsed.GetValue(maxOutput) };
            var answer = new StringBuilder();
            var reasoning = new StringBuilder();
            JsonElement usage = default;
            var json = context.Output.Format == OutputFormat.Json;
            await foreach (var item in connected.Client.PostEventsAsync("/api/v1/models/chat", request, cancellationToken))
            {
                using var document = JsonDocument.Parse(item.Data);
                var data = document.RootElement;
                var text = data.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
                switch (item.Event)
                {
                    case "content.delta":
                        answer.Append(text);
                        if (!json)
                        {
                            await context.Environment.Out.WriteAsync(text.AsMemory(), cancellationToken);
                        }

                        break;
                    case "reasoning.delta":
                        reasoning.Append(text);
                        break;
                    case "error":
                        if (!json)
                        {
                            await context.Environment.Out.WriteLineAsync(cancellationToken);
                        }

                        throw new CliException($"The answer stopped: {data.GetProperty("detail").GetString()} ({data.GetProperty("code").GetString()})");
                    case "usage":
                        usage = data.GetProperty("usage").Clone();
                        break;
                    case "message.completed":
                        if (json)
                        {
                            context.Output.Result(
                                new
                                {
                                    model = reference,
                                    text = answer.ToString(),
                                    reasoning = reasoning.Length > 0 ? reasoning.ToString() : null,
                                    finishReason = data.GetProperty("finishReason").GetString(),
                                    usage = new { inputTokens = usage.GetProperty("inputTokens").GetInt64(), outputTokens = usage.GetProperty("outputTokens").GetInt64(), durationMilliseconds = usage.GetProperty("durationMilliseconds").GetDouble() },
                                },
                                string.Empty);
                        }
                        else
                        {
                            await context.Environment.Out.WriteLineAsync(cancellationToken);
                            context.Output.Message($"{reference}: {UsageLine(usage)}");
                        }

                        break;
                }
            }

            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Embed(CliEnvironment environment)
    {
        var model = ModelOption("embedding");
        var texts = new Argument<string[]>("text") { Description = "The texts to embed, one an argument; the lines of standard input when none are given.", Arity = ArgumentArity.ZeroOrMore };
        var dimensions = new Option<int?>("--dimensions") { Description = "The length to ask for, where the model can shorten its vectors." };
        var command = new Command("embed", "Embed texts with a model and print the length and first values of each vector.") { model, texts, dimensions };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var inputs = context.Parsed.GetValue(texts) is { Length: > 0 } given
                ? given
                : (await context.Environment.In.ReadToEndAsync(cancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (inputs.Length == 0)
            {
                throw new CliException("Give the texts to embed, or pass them on standard input, one a line.", CliExitCodes.Usage);
            }

            using var connected = context.Connect(profile);
            var reference = await ModelOrDefaultAsync(connected, context, context.Parsed.GetValue(model), "embedding", cancellationToken);
            var answer = await connected.Client.V1.Models.Embed.PostAsync(
                new PlaygroundEmbedRequest { Model = reference, Inputs = [.. inputs], Dimensions = context.Parsed.GetValue(dimensions) },
                cancellationToken: cancellationToken);
            var vectors = VectorsOf(answer?.Vectors);
            var usage = answer?.Usage;
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(
                    new { model = answer?.Model, dimensions = answer?.Dimensions, vectors, usage = new { inputTokens = usage?.InputTokens, durationMilliseconds = usage?.DurationMilliseconds } },
                    string.Empty);
                return CliExitCodes.Success;
            }

            context.Output.Rows(
                [.. inputs.Zip(vectors, (text, vector) => new { text, vector })],
                ("Text", row => row.text),
                ("Dimensions", row => row.vector.Count.ToString(CultureInfo.InvariantCulture)),
                ("First values", row => string.Join(", ", row.vector.Take(4).Select(value => value.ToString("0.0000", CultureInfo.InvariantCulture))) + (row.vector.Count > 4 ? ", …" : string.Empty)));
            context.Output.Message(string.Create(CultureInfo.InvariantCulture, $"{answer?.Model}: {usage?.InputTokens ?? 0} tokens in, {(usage?.DurationMilliseconds ?? 0) / 1000:0.0} s"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Rerank(CliEnvironment environment)
    {
        var model = ModelOption("rerank");
        var query = new Option<string>("--query", "-q") { Description = "The query the documents are ranked against.", Required = true };
        var documents = new Argument<string[]>("document") { Description = "The texts to rank, one an argument.", Arity = ArgumentArity.OneOrMore };
        var top = new Option<int?>("--top-n") { Description = "How many of the best to return; all when not given." };
        var command = new Command("rerank", "Rank texts against a query with a rerank model and print each with its score, best first.") { model, query, documents, top };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var reference = await ModelOrDefaultAsync(api.Client, context, context.Parsed.GetValue(model), "rerank", cancellationToken);
            var answer = await api.SendAsync(
                HttpMethod.Post,
                "api/v1/models/rerank",
                new { model = reference, query = context.Parsed.GetValue(query), documents = context.Parsed.GetValue(documents), topN = context.Parsed.GetValue(top) },
                cancellationToken: cancellationToken);
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(answer, string.Empty);
                return CliExitCodes.Success;
            }

            context.Output.Rows(
                [.. DatasetCommands.Items(answer.GetProperty("results"))],
                ("#", row => DatasetCommands.Number(row, "index")),
                ("Score", row => row.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble().ToString("0.000", CultureInfo.InvariantCulture) : null),
                ("Text", row => DatasetCommands.Text(row, "document")));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Transcribe(CliEnvironment environment)
    {
        var model = new Option<string?>("--model", "-m") { Description = "The model, as model@instance@provider; the workspace's default speech-to-text model when not given." };
        var file = new Argument<FileInfo>("file") { Description = "The audio: WAV, MP3, OGG, WebM or MP4." };
        var language = new Option<string?>("--language") { Description = "The language spoken, such as en; detected when not given." };
        var command = new Command("transcribe", "Transcribe an audio file with a speech-to-text model and print the text.") { model, file, language };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var audio = context.Parsed.GetValue(file)!;
            if (!audio.Exists)
            {
                throw new CliException($"There is no file {audio.FullName}.", CliExitCodes.Usage);
            }

            var profile = context.SignedInProfile();
            using var api = new DatasetCommands.Api(context.Connect(profile));
            var query = new List<string>();
            if (context.Parsed.GetValue(model) is { Length: > 0 } named)
            {
                query.Add($"model={Uri.EscapeDataString(named)}");
            }

            if (context.Parsed.GetValue(language) is { Length: > 0 } spoken)
            {
                query.Add($"language={Uri.EscapeDataString(spoken)}");
            }

            var stream = audio.OpenRead();
            await using (stream)
            {
                using var content = new StreamContent(stream);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(AudioType(audio.Extension));
                var answer = await api.SendContentAsync(HttpMethod.Post, $"api/v1/speech/transcriptions{(query.Count > 0 ? "?" + string.Join('&', query) : string.Empty)}", content, cancellationToken);
                context.Output.Result(answer, DatasetCommands.Text(answer, "text") ?? string.Empty);
            }

            return CliExitCodes.Success;
        }));
        return command;
    }

    /// <summary>The media type of an audio file, by its extension.</summary>
    internal static string AudioType(string extension) => extension.ToUpperInvariant() switch
    {
        ".WAV" => "audio/wav",
        ".MP3" => "audio/mpeg",
        ".OGG" or ".OGA" or ".OPUS" => "audio/ogg",
        ".WEBM" => "audio/webm",
        ".MP4" or ".M4A" => "audio/mp4",
        _ => "application/octet-stream",
    };

    private static Command Speak(CliEnvironment environment)
    {
        var model = new Option<string?>("--model", "-m") { Description = "The model, as model@instance@provider; the workspace's default text-to-speech model when not given." };
        var words = new Argument<string[]>("text") { Description = "What to say; standard input when not given.", Arity = ArgumentArity.ZeroOrMore };
        var voice = new Option<string?>("--voice") { Description = "The voice, as the model names it." };
        var output = new Option<FileInfo>("--out") { Description = "The audio file to write; its extension (.mp3, .wav or .ogg) chooses the format.", Required = true };
        var command = new Command("speak", "Turn text into speech with a text-to-speech model and write the audio to a file.") { model, words, voice, output };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var text = await PromptOfAsync(context, context.Parsed.GetValue(words), cancellationToken);
            var target = context.Parsed.GetValue(output)!;
            var mediaType = AudioType(target.Extension);
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/v1/speech/synthesis", UriKind.Relative))
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { text, model = context.Parsed.GetValue(model), voice = context.Parsed.GetValue(voice), mediaType = mediaType == "application/octet-stream" ? null : mediaType }),
            };
            using var response = await connected.Client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new CliException($"The speech was not made ({(int)response.StatusCode}): {detail}");
            }

            var file = target.Create();
            long bytes;
            await using (file)
            {
                await response.Content.CopyToAsync(file, cancellationToken);
                bytes = file.Length;
            }

            context.Output.Result(new { path = target.FullName, bytes, mediaType = response.Content.Headers.ContentType?.MediaType }, $"Wrote {bytes} bytes of {response.Content.Headers.ContentType?.MediaType} to {target.FullName}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    // The generated client keeps an array of arrays of numbers untyped.
    private static List<List<double>> VectorsOf(UntypedNode? node) =>
        node is UntypedArray rows
            ? [.. rows.GetValue().Select(row => row is UntypedArray values ? values.GetValue().Select(NumberOf).ToList() : [])]
            : [];

    private static double NumberOf(UntypedNode node) => node switch
    {
        UntypedDouble value => value.GetValue(),
        UntypedFloat value => value.GetValue(),
        UntypedDecimal value => (double)value.GetValue(),
        UntypedLong value => value.GetValue(),
        UntypedInteger value => value.GetValue(),
        _ => double.NaN,
    };
}
