using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Lifecycle;

/// <summary>Writes one archive of a tenant's data (design 02, section 10; design 09, section 5; TEN-9): a zip of a manifest, a file of
/// newline-delimited JSON for each kind of record, the content of each file under <c>files/</c>, and the tenant's audit chain as an export that
/// verifies by itself (<c>audit.ndjson</c>, the format of WP-3.8's record). Records are read through the store interfaces, so content is
/// written decrypted; settings hold references to secrets, never secrets. What a memory provider, Prism-RAG or Prism Gateway holds for the
/// tenant is exported by that system's own export, which the manifest says.</summary>
internal sealed class TenantExporter(IServiceProvider services)
{
    /// <summary>The format the manifest names.</summary>
    public const string Format = "prism-agents.tenant-export";

    /// <summary>The version of the format.</summary>
    public const int FormatVersion = 1;

    private const int Page = 200;

    // The options Microsoft.Extensions.AI serialises with, in snake case: the identifiers write their text through their own converters.
    private static readonly JsonSerializerOptions Json = new(AIJsonUtilities.DefaultOptions) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = false };

    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);

    /// <summary>Writes the archive.</summary>
    /// <returns>The number of records of each file of the archive.</returns>
    public async ValueTask<IReadOnlyDictionary<string, long>> WriteAsync(TenantId tenant, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var tenants = services.GetRequiredService<ITenantStore>();
        var record = await tenants.GetAsync(tenant, ct) ?? throw Errors.TenantNotFound(tenant);
        var time = services.GetRequiredService<TimeProvider>();
        var exportedAt = time.GetUtcNow();
        await using (var zip = await ZipArchive.CreateAsync(destination, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct))
        {
            await LinesAsync(zip, "tenant.ndjson", One(record), ct);
            await LinesAsync(zip, "settings.ndjson", SettingsAsync(tenants, tenant, record.SettingsVersion, ct), ct);
            await LinesAsync(zip, "quotas.ndjson", Many(await tenants.ReadQuotasAsync(tenant, ct)), ct);

            var sessions = services.GetRequiredService<ISessionStore>();
            var sessionList = await SessionsAsync(sessions, tenant, ct);
            await LinesAsync(zip, "sessions.ndjson", Many(sessionList), ct);
            await LinesAsync(zip, "messages.ndjson", MessagesAsync(sessions, tenant, sessionList, ct), ct);

            var runs = await new DataEraser(services).AllAsync(tenant, new RunQuery(), ct);
            await LinesAsync(zip, "runs.ndjson", Many(runs), ct);
            await LinesAsync(zip, "steps.ndjson", StepsAsync(tenant, runs, ct), ct);
            await LinesAsync(zip, "context_items.ndjson", ContextItemsAsync(tenant, runs, ct), ct);
            await LinesAsync(zip, "events.ndjson", EventsAsync(tenant, runs, ct), ct);

            var files = services.GetRequiredService<IFileStore>();
            var fileList = await FilesAsync(files, tenant, ct);
            await LinesAsync(zip, "files.ndjson", Many(fileList), ct);
            foreach (var file in fileList)
            {
                var entry = zip.CreateEntry($"files/{file.Id.Value}", CompressionLevel.Optimal);
                await using var target = await entry.OpenAsync(ct);
                await using var source = await files.OpenReadAsync(tenant, file.Id, ct);
                await source.CopyToAsync(target, ct);
            }

            await LinesAsync(zip, "operations.ndjson", Many(await services.GetRequiredService<ITenantDataStore>().ListOperationsAsync(tenant, ct)), ct);

            var audit = zip.CreateEntry("audit.ndjson", CompressionLevel.Optimal);
            await using (var stream = await audit.OpenAsync(ct))
            {
                var summary = await AuditExport.WriteAsync(services.GetRequiredService<IAuditStore>(), tenant, AuditRange.All, stream, time, ct);
                _counts["audit.ndjson"] = summary.Records;
            }

            var manifest = new JsonObject
            {
                ["format"] = Format,
                ["version"] = FormatVersion,
                ["tenant"] = tenant.Value,
                ["exported_at"] = exportedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["files"] = new JsonObject([.. _counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => KeyValuePair.Create(c.Key, (JsonNode?)c.Value))]),
                ["content"] = "decrypted",
                ["not_included"] = new JsonArray(
                    "checkpoints: they hold a cursor and no content",
                    "long-term memory and Prism-RAG: exported by each system's own export",
                    "Prism Gateway's usage records and settings: exported by Prism Gateway's own export",
                    "secrets: settings hold references to them, never their values"),
            };
            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using var manifestStream = await manifestEntry.OpenAsync(ct);
            await manifestStream.WriteAsync(Encoding.UTF8.GetBytes(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), ct);
        }

        return _counts;
    }

    private async ValueTask LinesAsync<T>(ZipArchive zip, string name, IAsyncEnumerable<T> items, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = await entry.OpenAsync(ct);
        long count = 0;
        await foreach (var item in items.WithCancellation(ct))
        {
            await JsonSerializer.SerializeAsync(stream, item, Json.GetTypeInfo<T>(), ct);
            stream.WriteByte((byte)'\n');
            count++;
        }

        _counts[name] = count;
    }

    private static async IAsyncEnumerable<T> One<T>(T item)
    {
        await Task.CompletedTask;
        yield return item;
    }

    private static async IAsyncEnumerable<T> Many<T>(IEnumerable<T> items)
    {
        await Task.CompletedTask;
        foreach (var item in items)
        {
            yield return item;
        }
    }

    private static async IAsyncEnumerable<TenantSettingsVersion> SettingsAsync(ITenantStore tenants, TenantId tenant, int current, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        for (var version = 1; version <= current; version++)
        {
            if (await tenants.ReadSettingsAsync(tenant, version, ct) is { } settings)
            {
                yield return settings;
            }
        }
    }

    private static async ValueTask<List<SessionRecord>> SessionsAsync(ISessionStore sessions, TenantId tenant, CancellationToken ct)
    {
        var all = new List<SessionRecord>();
        string? cursor = null;
        do
        {
            var page = await sessions.ListAsync(tenant, new SessionQuery { Limit = Page, Cursor = cursor }, ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }

    private static async IAsyncEnumerable<StoredMessage> MessagesAsync(ISessionStore store, TenantId tenant, List<SessionRecord> sessions, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var session in sessions)
        {
            await foreach (var message in store.ReadMessagesAsync(tenant, session.Id, MessageRange.All, ct))
            {
                yield return message;
            }
        }
    }

    private async IAsyncEnumerable<StepRecord> StepsAsync(TenantId tenant, List<RunRecord> runs, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var journal = services.GetRequiredService<IStepJournal>();
        foreach (var run in runs)
        {
            for (var step = 0; step <= run.NextStep; step++)
            {
                if ((await journal.ReadAsync(tenant, run.Id, step, ct)).Step is { } record)
                {
                    yield return record;
                }
            }
        }
    }

    private async IAsyncEnumerable<ContextItemRecord> ContextItemsAsync(TenantId tenant, List<RunRecord> runs, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (services.GetService<IContextItemStore>() is not { } items)
        {
            yield break;
        }

        foreach (var run in runs)
        {
            foreach (var item in await items.ReadAsync(tenant, run.Id, ct))
            {
                yield return item;
            }
        }
    }

    private async IAsyncEnumerable<JsonObject> EventsAsync(TenantId tenant, List<RunRecord> runs, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (services.GetService<IRunHost>() is not { } host)
        {
            yield break;
        }

        foreach (var run in runs)
        {
            await foreach (var stored in host.ReadEventsAsync(tenant, run.Id, 0, follow: false, ct))
            {
                yield return new JsonObject
                {
                    ["run"] = run.Id.Value,
                    ["sequence"] = stored.Sequence,
                    ["at"] = stored.At.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    ["type"] = stored.Event.GetType().Name,
                    ["event"] = JsonSerializer.SerializeToNode(stored.Event, Json.GetTypeInfo(stored.Event.GetType())),
                };
            }
        }
    }

    private static async ValueTask<List<FileRecord>> FilesAsync(IFileStore files, TenantId tenant, CancellationToken ct)
    {
        var all = new List<FileRecord>();
        string? cursor = null;
        do
        {
            var page = await files.ListAsync(tenant, new FileQuery { Limit = Page, Cursor = cursor }, ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }
}
