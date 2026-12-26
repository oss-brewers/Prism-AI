using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>How checkpoints are stored.</summary>
public sealed record CheckpointStoreOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Runs:Checkpoints";

    /// <summary>The largest payload stored, after compression.</summary>
    public int MaximumPayloadBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>Whether payloads are compressed.</summary>
    public bool Compress { get; init; } = true;
}

/// <summary>A checkpoint is larger than the store takes.</summary>
public sealed class CheckpointTooLargeException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CheckpointTooLargeException()
        : this("The checkpoint is larger than the store takes.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CheckpointTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public CheckpointTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The checkpoint store of every workflow host (design document 04, section 6.5; document 02, section 4.8), over
/// <c>workflow_checkpoints</c>. A session is a run, named by its id. The value is kept in an envelope (format, framework
/// version, definition hash, whether it is compressed), so that an upgrade can tell an older checkpoint; it is
/// compressed with Brotli and capped, since state should hold handles to data, not the data. Checkpoints belong to the
/// current workspace: they are written and read under its row-level security.
/// </summary>
internal sealed class PostgresCheckpointStore(IServiceScopeFactory scopes, CheckpointStoreOptions options, TimeProvider clock) : ICheckpointStore<JsonElement>
{
    /// <summary>The format of a stored value.</summary>
    public const string Format = "json";

    /// <summary>The version of the framework that writes the checkpoints.</summary>
    public static string FrameworkVersion { get; } =
        typeof(Workflow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Workflow).Assembly.GetName().Version?.ToString() ?? "unknown";

    private readonly IdFactory _ids = new(clock);

    /// <inheritdoc />
    public async ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
    {
        var run = RunOf(sessionId);
        var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A checkpoint belongs to a workspace: create it inside a workspace scope.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        var payload = options.Compress ? Compress(bytes) : bytes;
        if (payload.Length > options.MaximumPayloadBytes)
        {
            throw new CheckpointTooLargeException(
                $"The checkpoint of run {run} is {payload.Length} bytes, more than the {options.MaximumPayloadBytes} bytes the store takes. Keep large data in the blob store and put a handle to it in the workflow state.");
        }

        var id = _ids.NewGuid();
        Guid? parentId = parent is null ? null : Guid.Parse(parent.CheckpointId);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();

        // The definition hash is the run's, when the run is known; a checkpoint of a run without a row has none.
        var hash = await context.Runs.Where(row => row.Id == run).Select(row => row.DefinitionHash).SingleOrDefaultAsync().ConfigureAwait(false);
        context.Checkpoints.Add(new WorkflowCheckpointRow
        {
            WorkspaceId = workspace,
            RunId = run,
            CheckpointId = id,
            ParentCheckpointId = parentId,
            CreatedAt = clock.GetUtcNow(),
            Envelope = CheckpointEnvelopeMigrator.Write(new CheckpointEnvelope(Format, FrameworkVersion, hash, options.Compress) { PayloadSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) }),
            Payload = payload,
        });
        await context.SaveChangesAsync().ConfigureAwait(false);
        return new CheckpointInfo(sessionId, id.ToString());
    }

    /// <inheritdoc />
    public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var run = RunOf(sessionId);
        var id = Guid.TryParse(key.CheckpointId, out var parsed) ? parsed : throw new KeyNotFoundException($"There is no checkpoint '{key.CheckpointId}' of run {run}.");
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
        var row = await context.Checkpoints.AsNoTracking().SingleOrDefaultAsync(checkpoint => checkpoint.RunId == run && checkpoint.CheckpointId == id).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"There is no checkpoint '{key.CheckpointId}' of run {run}.");
        var envelope = CheckpointEnvelopeMigrator.Read(row.Envelope, key.CheckpointId);
        var bytes = CheckpointEnvelopeMigrator.Open(envelope, envelope.Compressed ? Decompress(row.Payload) : row.Payload, key.CheckpointId);
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null)
    {
        var run = RunOf(sessionId);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
        var query = context.Checkpoints.AsNoTracking().Where(checkpoint => checkpoint.RunId == run);
        if (withParent is not null)
        {
            var parent = Guid.TryParse(withParent.CheckpointId, out var parsed) ? parsed : Guid.Empty;
            query = query.Where(checkpoint => checkpoint.ParentCheckpointId == parent);
        }

        var ids = await query.OrderBy(checkpoint => checkpoint.Position).Select(checkpoint => checkpoint.CheckpointId).ToListAsync().ConfigureAwait(false);
        return [.. ids.Select(id => new CheckpointInfo(sessionId, id.ToString()))];
    }

    /// <summary>The latest checkpoint of a run, or null when it has none.</summary>
    public static async ValueTask<CheckpointInfo?> LatestAsync(ICheckpointStore<JsonElement> store, RunId run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        cancellationToken.ThrowIfCancellationRequested();
        return (await store.RetrieveIndexAsync(run.ToString()).ConfigureAwait(false)).LastOrDefault();
    }

    private static RunId RunOf(string sessionId) =>
        RunId.TryParse(sessionId, out var run) ? run : throw new ArgumentException($"A checkpoint session is a run id; '{sessionId}' is not one.", nameof(sessionId));

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            brotli.Write(bytes);
        }

        return output.ToArray();
    }

    private static byte[] Decompress(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }

}

/// <summary>
/// The envelope a stored checkpoint is kept in (design document 04, section 6.5): its format, the framework version that
/// wrote it, the definition hash of its run, whether it is compressed, and from version 2 the SHA-256 of its payload.
/// </summary>
/// <param name="Format">The format of the payload; <c>json</c>.</param>
/// <param name="FrameworkVersion">The version of the framework that wrote it.</param>
/// <param name="DefinitionHash">The definition hash of the run's canvas, when the run is known.</param>
/// <param name="Compressed">Whether the payload is compressed with Brotli.</param>
public sealed record CheckpointEnvelope(string Format, string FrameworkVersion, string? DefinitionHash, bool Compressed)
{
    /// <summary>The version of the envelope.</summary>
    public int Version { get; init; } = CheckpointEnvelopeMigrator.CurrentVersion;

    /// <summary>The SHA-256 of the uncompressed payload, in hexadecimal; none in a version 1 envelope.</summary>
    public string? PayloadSha256 { get; init; }
}

/// <summary>A stored checkpoint this version cannot read: a format or envelope version it does not know, or a payload that is not what was stored.</summary>
public sealed class CheckpointFormatException : Exception
{
    /// <summary>The format or envelope version is not one this version reads.</summary>
    public const string UnsupportedCode = "checkpoint.format_unsupported";

    /// <summary>The payload's hash is not the one its envelope holds.</summary>
    public const string CorruptCode = "checkpoint.corrupt";

    /// <summary>Creates the exception.</summary>
    public CheckpointFormatException()
        : this(UnsupportedCode, "The checkpoint cannot be read.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CheckpointFormatException(string message)
        : this(UnsupportedCode, message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public CheckpointFormatException(string message, Exception innerException)
        : base(message, innerException) => Code = UnsupportedCode;

    /// <summary>Creates the exception with its code.</summary>
    public CheckpointFormatException(string code, string message)
        : base(message) => Code = code;

    /// <summary>One of the codes of this class.</summary>
    public string Code { get; }
}

/// <summary>
/// Reads the envelopes of stored checkpoints of every supported version and writes the current one (NFR-COMP-003).
/// Version 1, the format of WP-3.6, has no version and no payload hash, and is read as it is; version 2 adds the hash,
/// which a read checks. An envelope of another format or a later version is refused with a specific error, so that an
/// older host never resumes a run from a checkpoint it would misread. The range a release reads, from
/// <see cref="OldestVersion"/> to <see cref="CurrentVersion"/>, is part of the compatibility policy (WP-9.12): a release
/// reads every envelope the releases of its major version wrote, so a run suspended before a patch or minor upgrade
/// resumes after it; raising the oldest version is a major-version change, which the release notes give a drain step for.
/// </summary>
public static class CheckpointEnvelopeMigrator
{
    /// <summary>The oldest version this release reads: version 1, without a version or a payload hash (WP-3.6).</summary>
    public const int OldestVersion = 1;

    /// <summary>The version this release writes.</summary>
    public const int CurrentVersion = 2;

    /// <summary>The format of a payload this release reads and writes.</summary>
    public const string JsonFormat = "json";

    /// <summary>An envelope as JSON.</summary>
    public static string Write(CheckpointEnvelope envelope) => JsonSerializer.Serialize(envelope, JsonSerializerOptions.Web);

    /// <summary>An envelope of any supported version, in the current form.</summary>
    /// <exception cref="CheckpointFormatException">The envelope is of a format or version this release does not read.</exception>
    public static CheckpointEnvelope Read(string json, string checkpointId)
    {
        ArgumentNullException.ThrowIfNull(json);
        CheckpointEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<CheckpointEnvelope>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException exception)
        {
            throw new CheckpointFormatException($"The envelope of the checkpoint '{checkpointId}' is not valid: {exception.Message}", exception);
        }

        if (envelope is null)
        {
            throw new CheckpointFormatException(CheckpointFormatException.UnsupportedCode, $"The checkpoint '{checkpointId}' has no envelope.");
        }

        using var document = JsonDocument.Parse(json);
        var version = document.RootElement.TryGetProperty("version", out var stated) && stated.TryGetInt32(out var number) ? number : 1;
        if (envelope.Format != JsonFormat || version is < OldestVersion or > CurrentVersion)
        {
            throw new CheckpointFormatException(CheckpointFormatException.UnsupportedCode, $"The checkpoint '{checkpointId}' is in the format '{envelope.Format}', version {version}, which this version cannot read; it reads the format '{JsonFormat}' up to version {CurrentVersion}.");
        }

        return envelope with { Version = CurrentVersion, PayloadSha256 = version == 1 ? null : envelope.PayloadSha256 };
    }

    /// <summary>The payload of a checkpoint, uncompressed, checked against the hash its envelope holds.</summary>
    /// <exception cref="CheckpointFormatException">The payload is not the one stored.</exception>
    public static byte[] Open(CheckpointEnvelope envelope, byte[] payload, string checkpointId)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        if (envelope.PayloadSha256 is { } expected && !string.Equals(expected, Convert.ToHexStringLower(SHA256.HashData(payload)), StringComparison.Ordinal))
        {
            throw new CheckpointFormatException(CheckpointFormatException.CorruptCode, $"The payload of the checkpoint '{checkpointId}' is not the one its envelope describes.");
        }

        return payload;
    }
}
