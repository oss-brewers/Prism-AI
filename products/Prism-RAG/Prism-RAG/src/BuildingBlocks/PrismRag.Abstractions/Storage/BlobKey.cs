using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Storage;

/// <summary>
/// The key of a blob. Callers never build one from text: the factory methods produce the documented layout,
/// in which every key of a workspace starts with <c>ws/{workspace}/</c>, so a store can add its own
/// isolation by prefix. Platform files, such as layout model packs, live under <c>platform/</c>.
/// </summary>
[JsonConverter(typeof(BlobKeyJsonConverter))]
public readonly record struct BlobKey
{
    internal const string WorkspaceRoot = "ws";
    internal const string PlatformRoot = "platform";
    private const int MaximumLength = 1024;

    private BlobKey(string value) => Value = value;

    /// <summary>The key as the store sees it: segments separated by forward slashes.</summary>
    public string Value { get; }

    /// <summary>True for the default value, which names nothing.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <summary>The workspace the blob belongs to, or null for a platform file.</summary>
    public WorkspaceId? Workspace
    {
        get
        {
            if (IsEmpty)
            {
                return null;
            }

            var segments = Value.Split('/');
            return segments.Length > 2 && segments[0] == WorkspaceRoot && WorkspaceId.TryParse(segments[1], out var workspace)
                ? workspace
                : null;
        }
    }

    /// <summary>An uploaded original, addressed by its content: <c>ws/{workspace}/cas/{first two digits}/{sha256}</c>.</summary>
    public static BlobKey ContentAddressed(WorkspaceId workspace, ContentHash hash)
    {
        if (hash.IsEmpty)
        {
            throw new ArgumentException("A content-addressed key needs a hash.", nameof(hash));
        }

        var hex = hash.ToHex();
        return ForWorkspace(workspace, "cas", hex[..2], hex);
    }

    /// <summary>
    /// The result of an ingestion stage for a document, kept by the idempotency key of the stage's work so that a retry,
    /// a resumed run or a new generation of unchanged content with unchanged settings finds it again:
    /// <c>ws/{workspace}/doc/{document}/stage/{stage}/{key}/{file}</c>.
    /// </summary>
    public static BlobKey StageResult(WorkspaceId workspace, DocumentId document, string stage, string key, string fileName)
    {
        RequireNotEmpty(document.IsEmpty, nameof(document));
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return ForWorkspace(workspace, "doc", document.ToString(), "stage", stage, key, fileName);
    }

    /// <summary>An image extracted from a document: <c>ws/{workspace}/doc/{document}/img/{hash}.{extension}</c>.</summary>
    public static BlobKey DocumentImage(WorkspaceId workspace, DocumentId document, string hash, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        RequireNotEmpty(document.IsEmpty, nameof(document));
        return ForWorkspace(workspace, "doc", document.ToString(), "img", $"{hash}.{extension.TrimStart('.')}");
    }

    /// <summary>A file of a large artifact: <c>ws/{workspace}/artifact/{artifact}/{path}</c>.</summary>
    public static BlobKey Artifact(WorkspaceId workspace, string artifactId, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        return ForWorkspace(workspace, ["artifact", artifactId, .. SplitRelativePath(relativePath)]);
    }

    /// <summary>A file of a run: <c>ws/{workspace}/run/{run}/{path}</c>.</summary>
    public static BlobKey Run(WorkspaceId workspace, RunId run, string relativePath)
    {
        RequireNotEmpty(run.IsEmpty, nameof(run));
        return ForWorkspace(workspace, ["run", run.ToString(), .. SplitRelativePath(relativePath)]);
    }

    /// <summary>
    /// The avatar of a resource, such as an assistant: <c>ws/{workspace}/avatar/{kind}/{resource}/{version}</c>. Each new
    /// image is a new version, so that a cached image is never shown for its successor.
    /// </summary>
    public static BlobKey Avatar(WorkspaceId workspace, string kind, string resource, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return ForWorkspace(workspace, "avatar", kind, resource, version);
    }

    /// <summary>
    /// The preview of stored content (FR-FILE-007), converted once and kept by the content's SHA-256:
    /// <c>ws/{workspace}/preview/{sha256}.{extension}</c>.
    /// </summary>
    public static BlobKey Preview(WorkspaceId workspace, string sha256, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        return ForWorkspace(workspace, "preview", $"{sha256}.{extension}");
    }

    /// <summary>
    /// An upload a content scanner flagged (FR-FILE-008), kept apart from every other content of the workspace and never
    /// parsed or served: <c>ws/{workspace}/quarantine/{id}</c>.
    /// </summary>
    public static BlobKey Quarantine(WorkspaceId workspace, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ForWorkspace(workspace, "quarantine", id);
    }

    /// <summary>A short-lived file, removed after a day: <c>ws/{workspace}/tmp/{id}</c>.</summary>
    public static BlobKey Temporary(WorkspaceId workspace, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ForWorkspace(workspace, "tmp", id);
    }

    /// <summary>A file of a layout model pack: <c>platform/models/{pack}/{file}</c>.</summary>
    public static BlobKey ModelPack(string pack, string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pack);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        return Create([PlatformRoot, "models", pack, file]);
    }

    /// <summary>Reads a key a store returned, for example from a listing.</summary>
    /// <exception cref="ArgumentException">The text is not a valid key.</exception>
    public static BlobKey Parse(string value) =>
        TryParse(value, out var key)
            ? key
            : throw new ArgumentException(
                "A blob key starts with 'ws/{workspace}/' or 'platform/' and has no empty, '.' or '..' segments, backslashes or control characters.",
                nameof(value));

    /// <summary>Reads a key a store returned, and says whether it is valid.</summary>
    public static bool TryParse(string? value, out BlobKey key)
    {
        key = default;
        if (string.IsNullOrEmpty(value) || value.Length > MaximumLength)
        {
            return false;
        }

        var segments = value.Split('/');
        if (!segments.All(IsValidSegment))
        {
            return false;
        }

        var valid = segments[0] switch
        {
            WorkspaceRoot => segments.Length > 2 && WorkspaceId.TryParse(segments[1], out _),
            PlatformRoot => segments.Length > 1,
            _ => false,
        };

        if (valid)
        {
            key = new BlobKey(value);
        }

        return valid;
    }

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    internal static bool IsValidSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or ".." || segment != segment.Trim())
        {
            return false;
        }

        foreach (var character in segment)
        {
            if (char.IsControl(character) || character is '/' or '\\')
            {
                return false;
            }
        }

        return true;
    }

    private static BlobKey ForWorkspace(WorkspaceId workspace, params string[] segments)
    {
        RequireNotEmpty(workspace.IsEmpty, nameof(workspace));
        return Create([WorkspaceRoot, workspace.ToString(), .. segments]);
    }

    private static string[] SplitRelativePath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        return relativePath.Split('/');
    }

    private static BlobKey Create(string[] segments)
    {
        var invalid = Array.Find(segments, segment => !IsValidSegment(segment));
        if (invalid is not null)
        {
            throw new ArgumentException(
                $"'{invalid}' cannot be part of a blob key: a segment is not empty, '.' or '..', and holds no slashes or control characters.",
                nameof(segments));
        }

        var value = string.Join('/', segments);
        return value.Length <= MaximumLength
            ? new BlobKey(value)
            : throw new ArgumentException($"A blob key is at most {MaximumLength} characters.", nameof(segments));
    }

    private static void RequireNotEmpty(bool isEmpty, string name)
    {
        if (isEmpty)
        {
            throw new ArgumentException("A blob key cannot be built from an empty id.", name);
        }
    }
}

/// <summary>Writes a <see cref="BlobKey"/> as its text and refuses to read text that is not a valid key.</summary>
public sealed class BlobKeyJsonConverter : JsonConverter<BlobKey>
{
    /// <inheritdoc />
    public override BlobKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        BlobKey.TryParse(reader.GetString(), out var key)
            ? key
            : throw new JsonException("The value is not a valid blob key.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, BlobKey value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}

/// <summary>The start of a group of keys, for listing. Like a key it is built by factory methods only.</summary>
public readonly record struct BlobPrefix
{
    private BlobPrefix(string value) => Value = value;

    /// <summary>The prefix, ending in a forward slash.</summary>
    public string Value { get; }

    /// <summary>True for the default value, which selects nothing.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <summary>
    /// The prefixes every key lies under, the workspaces' and the platform's, so that a walk of them is a walk of the
    /// whole store, as a migration into another store makes (WP-9.6).
    /// </summary>
    public static IReadOnlyList<BlobPrefix> Roots { get; } = [new($"{BlobKey.WorkspaceRoot}/"), new($"{BlobKey.PlatformRoot}/")];

    /// <summary>Everything a workspace owns.</summary>
    public static BlobPrefix ForWorkspace(WorkspaceId workspace) => Create(workspace);

    /// <summary>Everything stored for one document.</summary>
    public static BlobPrefix ForDocument(WorkspaceId workspace, DocumentId document) =>
        document.IsEmpty
            ? throw new ArgumentException("A prefix cannot be built from an empty id.", nameof(document))
            : Create(workspace, "doc", document.ToString());

    /// <summary>Everything stored for one run.</summary>
    public static BlobPrefix ForRun(WorkspaceId workspace, RunId run) =>
        run.IsEmpty
            ? throw new ArgumentException("A prefix cannot be built from an empty id.", nameof(run))
            : Create(workspace, "run", run.ToString());

    /// <summary>The short-lived files of a workspace.</summary>
    public static BlobPrefix Temporary(WorkspaceId workspace) => Create(workspace, "tmp");

    /// <summary>The files of one layout model pack.</summary>
    public static BlobPrefix ModelPack(string pack) =>
        pack is not null && BlobKey.IsValidSegment(pack)
            ? new BlobPrefix($"{BlobKey.PlatformRoot}/models/{pack}/")
            : throw new ArgumentException("The name of a model pack is one key segment.", nameof(pack));

    /// <summary>True when the key lies under this prefix.</summary>
    public bool Contains(BlobKey key) => !IsEmpty && !key.IsEmpty && key.Value.StartsWith(Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    private static BlobPrefix Create(WorkspaceId workspace, params string[] segments) =>
        workspace.IsEmpty
            ? throw new ArgumentException("A prefix cannot be built from an empty id.", nameof(workspace))
            : new BlobPrefix(string.Join('/', [BlobKey.WorkspaceRoot, workspace.ToString(), .. segments]) + "/");
}
