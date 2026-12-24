using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage.InMemory;

/// <summary>What the in-memory stores share, keyed by tenant first (design 02, section 11). One lock guards it, so that each write is one
/// transaction, as it is in PostgreSQL: the step commit sees the run's next step, and the run's creation sees its session.</summary>
internal sealed class InMemoryStoreState(TimeProvider time, InMemoryStoreOptions options, ContentProtector content, FileLimits files)
{
    private readonly Dictionary<TenantId, TenantData> _tenants = [];

    public Lock Gate { get; } = new();

    public TimeProvider Time { get; } = time;

    public InMemoryStoreOptions Options { get; } = options;

    // Redaction of what is written (design 02, section 9); the in-memory stores keep nothing beyond the process, and encrypt nothing.
    public ContentProtector Content { get; } = content;

    // The limits of a file's write (design 10, section 15).
    public FileLimits Files { get; } = files;

    // Callers hold the gate.
    public TenantData For(TenantId tenant)
    {
        if (string.IsNullOrEmpty(tenant.Value))
        {
            throw new ArgumentException("The tenant is required; every operation of a store names one (TEN-3).", nameof(tenant));
        }

        if (!_tenants.TryGetValue(tenant, out var data))
        {
            data = new TenantData();
            _tenants[tenant] = data;
        }

        return data;
    }

    // Callers hold the gate. Null when the tenant has nothing, without creating it.
    public TenantData? Find(TenantId tenant) => _tenants.GetValueOrDefault(tenant);

    // Callers hold the gate. Every tenant that has data, for the work of the system scope (WP-3.10).
    public IEnumerable<KeyValuePair<TenantId, TenantData>> All => _tenants;

    public static string Sha256(JsonElement value) => Sha256(Encoding.UTF8.GetBytes(value.GetRawText()));

    public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Removes a run and everything that belongs to it. Callers hold the gate.
    public static void RemoveRun(TenantData data, RunId run)
    {
        if (data.Runs.Remove(run, out var entry) && entry.Record.IdempotencyKey is { } key)
        {
            data.IdempotencyKeys.Remove(key);
        }

        foreach (var file in data.Files.Values.Where(f => f.Record.Run == run).Select(f => f.Record.Id).ToList())
        {
            data.Files.Remove(file);
        }
    }

    internal sealed class TenantData
    {
        public Dictionary<RunId, RunEntry> Runs { get; } = [];

        public Dictionary<string, RunId> IdempotencyKeys { get; } = new(StringComparer.Ordinal);

        public Dictionary<SessionId, SessionEntry> Sessions { get; } = [];

        public TenantRecord? Record { get; set; }

        public List<TenantSettingsVersion> Settings { get; } = [];

        public Dictionary<QuotaKind, QuotaLimit> Quotas { get; } = [];

        public List<AuditRecord> Audit { get; } = [];

        public Dictionary<FileId, FileEntry> Files { get; } = [];

        // The operations of the tenant's life (WP-3.10); they stay when the tenant's data is erased.
        public Dictionary<OperationId, OperationRecord> Operations { get; } = [];
    }

    internal sealed class RunEntry(RunRecord record)
    {
        public RunRecord Record { get; set; } = record;

        public SortedDictionary<int, StepEntry> Steps { get; } = [];

        // The run's context items by step and provider key (WP-5.3); they go with the run.
        public SortedDictionary<(int Step, string Key), ContextItemRecord> ContextItems { get; } = new(ContextItemOrder.Instance);
    }

    internal sealed class ContextItemOrder : IComparer<(int Step, string Key)>
    {
        public static readonly ContextItemOrder Instance = new();

        public int Compare((int Step, string Key) x, (int Step, string Key) y) =>
            x.Step != y.Step ? x.Step.CompareTo(y.Step) : string.CompareOrdinal(x.Key, y.Key);
    }

    internal sealed class StepEntry(StepRecord record)
    {
        public StepRecord Record { get; set; } = record;

        public List<ToolCallView> Calls { get; } = [];
    }

    internal sealed class SessionEntry(SessionRecord record)
    {
        public SessionRecord Record { get; set; } = record;

        public List<StoredMessage> Messages { get; } = [];
    }

    internal sealed class FileEntry(FileRecord record, List<byte[]> chunks)
    {
        public FileRecord Record { get; } = record;

        public List<byte[]> Chunks { get; } = chunks;
    }
}
