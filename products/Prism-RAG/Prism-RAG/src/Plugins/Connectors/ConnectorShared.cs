using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors;

/// <summary>The settings of a data source as a connector reads them: its own, with the link's scope under <c>scope</c>.</summary>
internal readonly struct ConnectorSettings(JsonElement settings)
{
    public string? Text(string name) =>
        Find(name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text.Trim() : null;

    public bool Flag(string name, bool fallback) =>
        Find(name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : fallback;

    public int Number(string name, int fallback) =>
        Find(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : fallback;

    public JsonElement? Element(string name) => Find(name);

    /// <summary>A setting of the link's scope, which narrows the source's.</summary>
    public string? Scoped(string name) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object
        && scope.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    /// <summary>The address in a setting, or why it is not one.</summary>
    public Uri? Address(string name) => Text(name) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;

    private JsonElement? Find(string name) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? value : null;
}

/// <summary>What a connector needs of the platform: the credential's value, its HTTP calls and the way it batches a listing.</summary>
internal static class ConnectorSupport
{
    /// <summary>How many items one batch of a sync carries.</summary>
    public const int BatchSize = 100;

    /// <summary>The value of the credential a data source signs in with, or null without one.</summary>
    public static async Task<string?> SecretAsync(ConnectorConfig config, ISecretStore secrets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secrets);
        return config.Credential is { } credential && !credential.Secret.IsEmpty
            ? await secrets.RevealAsync(credential.Secret, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>A user name and password kept together as the platform keeps a <c>basic</c> credential.</summary>
    public static (string User, string Password)? Basic(string? secret)
    {
        if (secret is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(secret);
            return document.RootElement.TryGetProperty("username", out var user) && document.RootElement.TryGetProperty("password", out var password)
                ? (user.GetString() ?? string.Empty, password.GetString() ?? string.Empty)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The <c>Authorization</c> value of a user name and password.</summary>
    public static string BasicHeader(string user, string password) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));

    /// <summary>Sends a request through the guarded client and returns the successful answer; any other is the port's failure.</summary>
    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, TimeProvider clock, CancellationToken cancellationToken) =>
        ConnectorHttp.SendAsync(client, request, clock, cancellationToken);

    /// <summary>The body of a successful answer as text.</summary>
    public static async Task<string> TextAsync(HttpClient client, HttpRequestMessage request, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, request, clock, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The body of a successful answer as a stream the caller disposes, read whole so that the answer can go.</summary>
    public static async Task<Stream> StreamAsync(HttpClient client, HttpRequestMessage request, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, request, clock, cancellationToken).ConfigureAwait(false);
        var buffer = new MemoryStream();
        await response.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;
        return buffer;
    }

    /// <summary>
    /// The batches of a listing in the order of its keys, from after the checkpoint: each batch's checkpoint is its last
    /// key, and the last batch has none, so that the next sync lists from the start.
    /// </summary>
    public static async IAsyncEnumerable<SourceBatch> BatchesAsync(IAsyncEnumerable<SourceItem> listing, string? checkpoint, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var batch = new List<SourceItem>(BatchSize);
        await foreach (var item in listing.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (checkpoint is not null && string.CompareOrdinal(item.Reference.ExternalId, checkpoint) <= 0)
            {
                continue;
            }

            if (batch.Count == BatchSize)
            {
                yield return new SourceBatch([.. batch], batch[^1].Reference.ExternalId);
                batch.Clear();
            }

            batch.Add(item);
        }

        yield return new SourceBatch([.. batch], null);
    }

    /// <summary>A check of the settings: the faults found, or a valid outcome when there are none.</summary>
    public static ValidationOutcome Outcome(List<ValidationIssue> issues) =>
        issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);

    /// <summary>The validation of a source: its settings first, then one call, whose failure is told as an issue.</summary>
    public static async Task<ValidationOutcome> ValidateAsync(List<ValidationIssue> issues, Func<Task> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(call);
        if (issues.Count > 0)
        {
            return Outcome(issues);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await call().ConfigureAwait(false);
            return ValidationOutcome.Valid;
        }
        catch (AuthenticationPortException failure)
        {
            return ValidationOutcome.Invalid(new ValidationIssue("credential", failure.Message));
        }
        catch (PermanentPortException failure)
        {
            return ValidationOutcome.Invalid(new ValidationIssue(string.Empty, failure.Message));
        }
    }

    /// <summary>A date as the sources write it: ISO 8601 or RFC 1123.</summary>
    public static DateTimeOffset? Date(string? text) =>
        text is { Length: > 0 } && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

    /// <summary>The last segment of a path, as a document's name.</summary>
    public static string NameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    /// <summary>The folder of a path, as an item's path.</summary>
    public static string FolderOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var slash = path.TrimEnd('/').LastIndexOf('/', StringComparison.Ordinal);
        return slash <= 0 ? "/" : "/" + path[..slash].TrimStart('/');
    }
}
