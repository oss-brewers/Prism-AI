using System.Text.Json;
using Prism.Studio.Apps.Domain;

namespace Prism.Studio.Apps.Chat;

/// <summary>A field a chat asks for before its first turn (T9.1; design 06, section 2): from the settings, or from a flow's <c>begin</c>.</summary>
/// <param name="Name">The field's name, as the run's <c>fields</c> carry it.</param>
/// <param name="Label">What the person reads.</param>
/// <param name="Type">Its type: <c>text</c>, <c>number</c>, <c>boolean</c> or <c>choice</c>.</param>
/// <param name="Required">Whether the first turn must give it.</param>
public sealed record ChatField(string Name, string Label, string Type, bool Required)
{
    /// <summary>The choices of a <c>choice</c> field.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];
}

/// <summary>What a chat's attachments may be (T9.1): how many to a turn, how large each, and of which media types.</summary>
/// <param name="Enabled">Whether files may be attached.</param>
/// <param name="MaxFiles">The most files a turn names.</param>
/// <param name="MaxBytes">The largest file, in bytes.</param>
/// <param name="MediaTypes">The media types allowed; a type ending in <c>/*</c> allows every subtype.</param>
public sealed record AttachmentRules(bool Enabled, int MaxFiles, long MaxBytes, IReadOnlyList<string> MediaTypes)
{
    /// <summary>The rules of a chat whose settings name none: 5 files of 10 MB, of text, PDF, office documents and images.</summary>
    public static AttachmentRules Default { get; } = new(true, 5, 10L * 1024 * 1024,
    [
        "text/*", "image/png", "image/jpeg", "image/gif", "image/webp", "application/pdf", "application/json",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    ]);

    /// <summary>The ceiling of any chat's settings: 20 files of 50 MB.</summary>
    public const long CeilingBytes = 50L * 1024 * 1024;

    /// <summary>Whether a media type is allowed.</summary>
    public bool Allows(string mediaType)
    {
        ArgumentNullException.ThrowIfNull(mediaType);
        var type = mediaType.Split(';')[0].Trim();
        return MediaTypes.Any(allowed => allowed.EndsWith("/*", StringComparison.Ordinal)
            ? type.StartsWith(allowed[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(allowed, type, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A chat app's settings (T9.1; L02, section 6; design 06, section 2), read from the app's <c>settings</c>: the greeting, suggested
/// prompts, the fields asked before the first turn, whether reasoning and tool calls are shown, the attachment rules, whether a run is cancelled
/// when its person leaves, and whether follow-up questions are suggested after an answer. A setting left out takes its default; one of the wrong
/// type is ignored, so that a stored document never stops a chat.</summary>
public sealed record ChatSettings
{
    private static readonly string[] ThemeSlots = ["brand"];

    /// <summary>What the chat opens with.</summary>
    public string? Greeting { get; init; }

    /// <summary>Prompts offered before the first turn.</summary>
    public IReadOnlyList<string> SuggestedPrompts { get; init; } = [];

    /// <summary>The fields asked before the first turn.</summary>
    public IReadOnlyList<ChatField> Fields { get; init; } = [];

    /// <summary>Whether the model's reasoning is shown to the person.</summary>
    public bool ShowReasoning { get; init; }

    /// <summary>Whether tool calls are shown to the person.</summary>
    public bool ShowToolCalls { get; init; } = true;

    /// <summary>What may be attached.</summary>
    public AttachmentRules Attachments { get; init; } = AttachmentRules.Default;

    /// <summary>Whether a run is cancelled 10 seconds after its only stream closes (L07, section 6).</summary>
    public bool CancelOnLeave { get; init; }

    /// <summary>Whether up to three follow-up questions are suggested after an answer.</summary>
    public bool FollowUps { get; init; }

    /// <summary>The site's colours for the embedded page (T9.2), by slot (<c>brand</c>), each a colour of the form <c>#rrggbb</c>; anything else is
    /// left out, so that a stored value never reaches a page as more than a colour.</summary>
    public IReadOnlyDictionary<string, string> Theme { get; init; } = new Dictionary<string, string>();

    /// <summary>An app's chat settings.</summary>
    public static ChatSettings Of(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Read(app.Settings);
    }

    /// <summary>Chat settings from a settings document.</summary>
    public static ChatSettings Read(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            return new ChatSettings();
        }

        var attachments = AttachmentRules.Default;
        if (settings.TryGetProperty("attachments", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            attachments = new AttachmentRules(
                Bool(a, "enabled") ?? true,
                Math.Clamp(Int(a, "maxFiles") ?? attachments.MaxFiles, 1, 20),
                Math.Clamp(Long(a, "maxBytes") ?? attachments.MaxBytes, 1, AttachmentRules.CeilingBytes),
                Strings(a, "mediaTypes") is { Count: > 0 } types ? types : attachments.MediaTypes);
        }

        return new ChatSettings
        {
            Greeting = Text(settings, "greeting"),
            SuggestedPrompts = Strings(settings, "suggestedPrompts") ?? [],
            Fields = FieldsOf(settings),
            ShowReasoning = Bool(settings, "showReasoning") ?? false,
            ShowToolCalls = Bool(settings, "showToolCalls") ?? true,
            Attachments = attachments,
            CancelOnLeave = Bool(settings, "cancelOnLeave") ?? false,
            FollowUps = Bool(settings, "followUps") ?? false,
            Theme = ThemeOf(settings),
        };
    }

    private static Dictionary<string, string> ThemeOf(JsonElement settings)
    {
        var theme = new Dictionary<string, string>(StringComparer.Ordinal);
        if (settings.TryGetProperty("theme", out var colours) && colours.ValueKind == JsonValueKind.Object)
        {
            foreach (var colour in colours.EnumerateObject())
            {
                if (ThemeSlots.Contains(colour.Name) && colour.Value.ValueKind == JsonValueKind.String && IsColour(colour.Value.GetString()!))
                {
                    theme[colour.Name] = colour.Value.GetString()!;
                }
            }
        }

        return theme;
    }

    private static bool IsColour(string value) => value is ['#', _, _, _, _, _, _] && value.Skip(1).All(char.IsAsciiHexDigit);

    /// <summary>The fields a first turn lacks: the required ones it does not give a value for.</summary>
    public IReadOnlyList<string> Missing(JsonElement fields) =>
        [.. Fields.Where(f => f.Required && (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(f.Name, out var v)
            || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || (v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString()))))
            .Select(f => f.Name)];

    private static List<ChatField> FieldsOf(JsonElement settings)
    {
        var fields = new List<ChatField>();
        if (!settings.TryGetProperty("fields", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return fields;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "name") is { Length: > 0 } name)
            {
                fields.Add(new ChatField(name, Text(item, "label") ?? name, Text(item, "type") ?? "text", Bool(item, "required") ?? false)
                {
                    Choices = Strings(item, "choices") ?? [],
                });
            }
        }

        return fields;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static List<string>? Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length > 0)]
            : null;
}
