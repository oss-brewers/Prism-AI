using System.Globalization;
using System.Text.Json;

namespace Prism.Agents.PrismWorkflow;

/// <summary>What Prism AI Workflow stores as the modified input of an approval with an edit (design 08, section 4.2; WP-4.7): the SHA-256 of the
/// edited arguments, as <c>{"argumentsSha256":"&lt;hex&gt;"}</c>, and nothing else. The edit itself is kept in the journal with the call
/// (<c>IStepJournal.RecordProposedArgumentsAsync</c>); the turn runs the call with the stored edit that the hash names, and takes a decision
/// that names none, or names it in another form, as a rejection.</summary>
internal static class EditReference
{
    private const string Property = "argumentsSha256";

    /// <summary>The modified input that names an edit by its hash.</summary>
    public static JsonElement Write(string sha256) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { [Property] = sha256 }, RunEventJson.Options);

    /// <summary>The hash a modified input names, or null for one that names none.</summary>
    public static string? Read(string? modifiedInputJson)
    {
        if (string.IsNullOrWhiteSpace(modifiedInputJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(modifiedInputJson);
            return document.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(Property, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: 64 } hash && hash.All(Uri.IsHexDigit)
                ? hash.ToLowerInvariant()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The step and call a request id names: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>; null for another run's, or another form.</summary>
    public static (int Step, string CallId)? Call(RunId run, string requestId)
    {
        var prefix = run + "/";
        if (requestId is null || !requestId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = requestId[prefix.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < rest.Length - 1 && int.TryParse(rest.AsSpan(0, slash), NumberStyles.None, CultureInfo.InvariantCulture, out var step)
            ? (step, rest[(slash + 1)..])
            : null;
    }
}
