using System.Text.Json;
using Prism.Studio.Apps.Running;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>A file of the last user message, as an image or file part gave it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Content">Its bytes.</param>
public sealed record OpenAiFile(string Name, string MediaType, byte[] Content);

/// <summary>A request of the OpenAI form, read (L07, section 9): the app its <c>model</c> names, the last user message with its files, the turns
/// before it, the session to continue, the visitor, and what the answer carries.</summary>
public sealed record OpenAiTurn
{
    /// <summary>The model as the request named it: <c>app/&lt;slug&gt;</c>.</summary>
    public required string Model { get; init; }

    /// <summary>The app's slug.</summary>
    public required string Slug { get; init; }

    /// <summary>The last user message's text.</summary>
    public required string Text { get; init; }

    /// <summary>The last user message's image and file parts.</summary>
    public IReadOnlyList<OpenAiFile> Files { get; init; } = [];

    /// <summary>The messages before the last, oldest first: the turn's history when there is no session.</summary>
    public IReadOnlyList<AppTurn> History { get; init; } = [];

    /// <summary>The extension field <c>session</c>: a session of the caller's to continue, <c>new</c> to start one, or null for none.</summary>
    public string? Session { get; init; }

    /// <summary><c>user</c>: the visitor's identifier.</summary>
    public string? User { get; init; }

    /// <summary>Whether the answer is streamed.</summary>
    public bool Stream { get; init; }

    /// <summary>The extension field <c>include_reasoning</c>: the model's reasoning in the answer.</summary>
    public bool IncludeReasoning { get; init; }

    /// <summary>The extension field <c>citations</c>: <c>inline</c> (the default) puts <c>[n]</c> markers in the text; <c>none</c> leaves them out.
    /// The structured form is in <c>prism.citations</c> either way.</summary>
    public bool InlineCitations { get; init; } = true;

    /// <summary>The fields given that the app's design decides instead, and the system messages, which a response header names.</summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];
}

/// <summary>Reads the requests of the OpenAI form (L07, section 9): <c>model</c> as <c>app/&lt;slug&gt;</c>; the last user message as the input,
/// image and file parts as attachments; earlier messages as the history; <c>user</c> as the visitor; sampling fields ignored; <c>tools</c> and
/// <c>tool_choice</c> refused, since an app's tools are its design's. A field that is neither OpenAI's nor an extension is refused, naming the
/// extensions.</summary>
public static class OpenAiRequests
{
    /// <summary>The prefix of a model that names an app.</summary>
    public const string AppPrefix = "app/";

    /// <summary>The extension fields of a request.</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["session", "include_reasoning", "citations"];

    /// <summary>The fields refused: an app's tools are its design's.</summary>
    public static IReadOnlySet<string> Refused { get; } = new HashSet<string>(StringComparer.Ordinal) { "tools", "tool_choice", "functions", "function_call", "parallel_tool_calls" };

    /// <summary>Chat completions' fields that the app's design decides, which are accepted and ignored.</summary>
    public static IReadOnlySet<string> ChatIgnored { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "temperature", "top_p", "max_tokens", "max_completion_tokens", "presence_penalty", "frequency_penalty", "stop", "seed", "response_format",
        "logprobs", "top_logprobs", "logit_bias", "metadata", "store", "service_tier", "modalities", "reasoning_effort", "prediction", "audio",
        "web_search_options", "prompt_cache_key", "safety_identifier", "verbosity",
    };

    /// <summary>Responses' fields that the app's design decides, which are accepted and ignored.</summary>
    public static IReadOnlySet<string> ResponsesIgnored { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "instructions", "temperature", "top_p", "max_output_tokens", "max_tool_calls", "metadata", "store", "reasoning", "text", "truncation",
        "service_tier", "include", "prompt_cache_key", "safety_identifier", "top_logprobs", "background",
    };

    private static readonly HashSet<string> ChatFields = new(StringComparer.Ordinal) { "model", "messages", "stream", "stream_options", "n", "user" };

    private static readonly HashSet<string> ResponsesFields = new(StringComparer.Ordinal) { "model", "input", "stream", "stream_options", "user", "previous_response_id", "conversation" };

    /// <summary>A chat completion's request, or the error that refuses it.</summary>
    public static Result<OpenAiTurn> ReadChat(JsonElement body)
    {
        if (Common(body, ChatFields, ChatIgnored) is { } refused)
        {
            return refused;
        }

        if (Integer(body, "n") is > 1)
        {
            return Invalid("n", "An app gives one answer: n is 1.");
        }

        if (!body.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array || messages.GetArrayLength() == 0)
        {
            return Invalid("messages", "Give the messages, the last of them the user's.");
        }

        var ignored = Ignored(body, ChatIgnored);
        var turns = new List<AppTurn>();
        var items = messages.EnumerateArray().ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var message = items[i];
            var role = Text(message, "role");
            switch (role)
            {
                case "system" or "developer":
                    // The app's design has its own instructions; the caller's are not sent to it.
                    if (!ignored.Contains(role))
                    {
                        ignored.Add(role);
                    }

                    continue;
                case "user" or "assistant" when !message.TryGetProperty("tool_calls", out _):
                    if (i == items.Count - 1)
                    {
                        if (role != "user")
                        {
                            return Invalid("messages", "The last message is the user's.");
                        }

                        var last = Parts(message, "text", "image_url", "file");
                        if (last.IsFailure)
                        {
                            return last.Error!;
                        }

                        return Turn(body, last.Value.Text, last.Value.Files, turns, ignored);
                    }

                    turns.Add(new AppTurn(role, Content(message) ?? string.Empty));
                    break;
                default:
                    return Invalid("messages", "A message is a system, user or assistant message: an app's tools are its design's, so a tool message has no place here.");
            }
        }

        return Invalid("messages", "The last message is the user's.");
    }

    /// <summary>A response's request, or the error that refuses it.</summary>
    public static Result<OpenAiTurn> ReadResponses(JsonElement body)
    {
        if (Common(body, ResponsesFields, ResponsesIgnored) is { } refused)
        {
            return refused;
        }

        if (body.TryGetProperty("previous_response_id", out var previous) && previous.ValueKind != JsonValueKind.Null)
        {
            return Invalid("previous_response_id", "A response is not kept: continue a conversation with the extension field session, or send its history in input.");
        }

        if (body.TryGetProperty("conversation", out var conversation) && conversation.ValueKind != JsonValueKind.Null)
        {
            return Invalid("conversation", "Continue a conversation with the extension field session.");
        }

        var ignored = Ignored(body, ResponsesIgnored);
        if (!body.TryGetProperty("input", out var input))
        {
            return Invalid("input", "Give the input: the user's message as text, or input items whose last is the user's message.");
        }

        if (input.ValueKind == JsonValueKind.String)
        {
            return input.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
                ? Turn(body, text, [], [], ignored)
                : Invalid("input", "The input is the user's message.");
        }

        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() == 0)
        {
            return Invalid("input", "The input is the user's message as text, or input items whose last is the user's message.");
        }

        var turns = new List<AppTurn>();
        var items = input.EnumerateArray().ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var type = Text(item, "type") ?? "message";
            var role = Text(item, "role");
            if (type != "message" || role is null)
            {
                return Invalid("input", "An input item is a message: an app's tools are its design's, so a function call or its output has no place here.");
            }

            switch (role)
            {
                case "system" or "developer":
                    if (!ignored.Contains(role))
                    {
                        ignored.Add(role);
                    }

                    continue;
                case "user" or "assistant":
                    if (i == items.Count - 1)
                    {
                        if (role != "user")
                        {
                            return Invalid("input", "The last input item is the user's message.");
                        }

                        var last = Parts(item, "input_text", "input_image", "input_file");
                        return last.IsFailure ? last.Error! : Turn(body, last.Value.Text, last.Value.Files, turns, ignored);
                    }

                    turns.Add(new AppTurn(role, Content(item) ?? string.Empty));
                    break;
                default:
                    return Invalid("input", "An input item is a system, user or assistant message.");
            }
        }

        return Invalid("input", "The last input item is the user's message.");
    }

    /// <summary>The app's slug a model names; null when it names no app.</summary>
    public static string? SlugOf(string? model) =>
        model is { Length: > 4 } && model.StartsWith(AppPrefix, StringComparison.Ordinal) && model.Length <= AppPrefix.Length + 100 ? model[AppPrefix.Length..] : null;

    /// <summary>The error of a model that names no app the caller may use.</summary>
    public static Error ModelNotFound(string? model) =>
        new("model_not_found", $"The model '{model}' does not exist or you do not have access to it. A model is app/<slug>; GET /openai/v1/models lists yours. Models themselves are served by Prism Gateway.", ErrorKind.NotFound)
        {
            Fields = [new FieldError("model", "model_not_found", "No such app.")],
        };

    /// <summary>The error of a request that is not right, naming the field.</summary>
    public static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    // What both endpoints check: a JSON object, no refused field, no unknown one, an app as the model.
    private static Error? Common(JsonElement body, HashSet<string> fields, IReadOnlySet<string> ignored)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Invalid("body", "The body is a JSON object.");
        }

        foreach (var property in body.EnumerateObject())
        {
            if (Refused.Contains(property.Name))
            {
                if (property.Value.ValueKind is JsonValueKind.Null || (property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() == 0))
                {
                    continue;
                }

                return Invalid(property.Name, $"An app's tools are its design's: {property.Name} is not taken.");
            }

            if (!fields.Contains(property.Name) && !ignored.Contains(property.Name) && !Extensions.Contains(property.Name))
            {
                return Invalid(property.Name, $"Unknown field {property.Name}. The extension fields are {string.Join(", ", Extensions)}.");
            }
        }

        if (SlugOf(Text(body, "model")) is null)
        {
            return ModelNotFound(Text(body, "model"));
        }

        if (body.TryGetProperty("citations", out var citations) && citations.ValueKind != JsonValueKind.Null && Text(body, "citations") is not ("inline" or "none"))
        {
            return Invalid("citations", "citations is inline or none.");
        }

        if (Text(body, "user") is { Length: > 200 })
        {
            return Invalid("user", "user is at most 200 characters.");
        }

        if (body.TryGetProperty("session", out var session) && session.ValueKind != JsonValueKind.Null
            && (session.ValueKind != JsonValueKind.String || (session.GetString() != "new" && !Guid.TryParse(session.GetString(), out _))))
        {
            return Invalid("session", "session names a session of yours, or is new to start one.");
        }

        return null;
    }

    private static List<string> Ignored(JsonElement body, IReadOnlySet<string> ignored) =>
        [.. body.EnumerateObject().Where(p => ignored.Contains(p.Name) && p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name)];

    private static Result<OpenAiTurn> Turn(JsonElement body, string text, IReadOnlyList<OpenAiFile> files, IReadOnlyList<AppTurn> history, IReadOnlyList<string> ignored)
    {
        if (string.IsNullOrWhiteSpace(text) && files.Count == 0)
        {
            return Invalid("messages", "The user's message has no text.");
        }

        var model = Text(body, "model")!;
        return new OpenAiTurn
        {
            Model = model,
            Slug = SlugOf(model)!,
            Text = text,
            Files = files,
            History = history,
            Session = Text(body, "session"),
            User = Text(body, "user") is { Length: > 0 } user ? user : null,
            Stream = body.TryGetProperty("stream", out var stream) && stream.ValueKind == JsonValueKind.True,
            IncludeReasoning = body.TryGetProperty("include_reasoning", out var reasoning) && reasoning.ValueKind == JsonValueKind.True,
            InlineCitations = Text(body, "citations") != "none",
            Ignored = ignored,
        };
    }

    // The last user message's parts: its text, and its images and files, which arrive as data, never as an address Studio would fetch.
    private static Result<(string Text, IReadOnlyList<OpenAiFile> Files)> Parts(JsonElement message, string textType, string imageType, string fileType)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind == JsonValueKind.Null)
        {
            return Invalid("messages", "The user's message has no content.");
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return (content.GetString() ?? string.Empty, (IReadOnlyList<OpenAiFile>)[]);
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return Invalid("messages", "A message's content is text or an array of parts.");
        }

        var text = new System.Text.StringBuilder();
        var files = new List<OpenAiFile>();
        foreach (var part in content.EnumerateArray())
        {
            var type = Text(part, "type");
            if (type == textType || type == "text")
            {
                text.Append(Text(part, "text"));
            }
            else if (type == imageType)
            {
                var url = part.TryGetProperty("image_url", out var image) ? image.ValueKind == JsonValueKind.Object ? Text(image, "url") : image.ValueKind == JsonValueKind.String ? image.GetString() : null : null;
                if (DataUrl(url) is not { } data)
                {
                    return Invalid("messages", "An image is given as a data URL (data:image/png;base64,…): Studio does not fetch addresses.");
                }

                files.Add(new OpenAiFile($"image-{files.Count + 1}{Extension(data.MediaType)}", data.MediaType, data.Content));
            }
            else if (type == fileType)
            {
                var holder = part.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.Object ? file : part;
                if (Text(holder, "file_id") is not null)
                {
                    return Invalid("messages", "A file is given with its data: Studio keeps no files of OpenAI's.");
                }

                var name = Text(holder, "filename") is { Length: > 0 } given ? Path.GetFileName(given.Replace('\\', '/')) : $"file-{files.Count + 1}";
                var raw = Text(holder, "file_data");
                var data = DataUrl(raw) ?? Base64(raw, MediaTypeOf(name));
                if (data is null)
                {
                    return Invalid("messages", "A file is given as file_data: a data URL, or its bytes in base64.");
                }

                files.Add(new OpenAiFile(name, data.Value.MediaType, data.Value.Content));
            }
            else
            {
                return Invalid("messages", $"A part of the user's message is text, an image or a file, not {type}.");
            }
        }

        return (text.ToString(), (IReadOnlyList<OpenAiFile>)files);
    }

    private static (string MediaType, byte[] Content)? DataUrl(string? url)
    {
        if (url is null || !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        var header = url[5..comma];
        if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var type = header[..^7];
        return Base64(url[(comma + 1)..], type.Length == 0 ? "application/octet-stream" : type.ToLowerInvariant());
    }

    private static (string MediaType, byte[] Content)? Base64(string? text, string mediaType)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        try
        {
            return (mediaType, Convert.FromBase64String(text));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string MediaTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".md" => "text/markdown",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    private static string Extension(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        _ => string.Empty,
    };

    /// <summary>A message's text: its content as a string, or its text parts joined.</summary>
    public static string? Content(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        return content.ValueKind == JsonValueKind.Array
            ? string.Concat(content.EnumerateArray().Where(p => Text(p, "type") is "text" or "input_text" or "output_text").Select(p => Text(p, "text")))
            : null;
    }

    /// <summary>A text field, or null.</summary>
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}
