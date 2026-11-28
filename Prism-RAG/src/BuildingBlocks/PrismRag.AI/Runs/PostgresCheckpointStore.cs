using System.IO.Compression;
using System.Reflection;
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
    public const string Section = "PrismRag:Runs:Checkpoints";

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
            Envelope = JsonSerializer.Serialize(new CheckpointEnvelope(Format, FrameworkVersion, hash, options.Compress), JsonSerializerOptions.Web),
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
        var envelope = JsonSerializer.Deserialize<CheckpointEnvelope>(row.Envelope, JsonSerializerOptions.Web)!;
        if (envelope.Format != Format)
        {
            throw new InvalidDataException($"The checkpoint '{key.CheckpointId}' is in the format '{envelope.Format}', which this version cannot read.");
        }

        var bytes = envelope.Compressed ? Decompress(row.Payload) : row.Payload;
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

    private sealed record CheckpointEnvelope(string Format, string FrameworkVersion, string? DefinitionHash, bool Compressed);
}
