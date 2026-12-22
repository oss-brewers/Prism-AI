using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Migration.Execution;

/// <summary>What the ledger keeps of one step: the Prism-RAG id it made and the fingerprint it made it from.</summary>
/// <param name="Target">The Prism-RAG id.</param>
/// <param name="Fingerprint">The step's fingerprint when it last ran.</param>
/// <param name="Kind">The kind of resource.</param>
/// <param name="At">When it last ran.</param>
internal sealed record LedgerEntry(
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("fingerprint")] string Fingerprint,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("at")] DateTimeOffset At);

/// <summary>
/// The import ledger (FR-MIG-003): for each step that succeeded, keyed by the source's id, the Prism-RAG id it made and
/// the fingerprint of what it sent. A second run reads it and makes nothing it records; a step whose source changed is
/// brought up to date instead. The file is written again after every step, through a temporary file, so that a run that
/// stops at any point loses nothing it made. It holds no secret.
/// </summary>
internal sealed class ImportLedger
{
    /// <summary>The value of the file's <c>format</c>.</summary>
    public const string Format = "prismrag.migration.ledger/1";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string? _path;
    private readonly Dictionary<string, LedgerEntry> _entries;
    private readonly Lock _gate = new();

    private ImportLedger(string? path, Dictionary<string, LedgerEntry> entries)
    {
        _path = path;
        _entries = entries;
    }

    /// <summary>The entries by step key.</summary>
    public IReadOnlyDictionary<string, LedgerEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, LedgerEntry>(_entries, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>A ledger kept in memory only, for a plan run and for tests.</summary>
    public static ImportLedger InMemory() => new(null, new Dictionary<string, LedgerEntry>(StringComparer.Ordinal));

    /// <summary>Opens the ledger in a file, or starts one there when the file does not exist.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The ledger.</returns>
    /// <exception cref="InvalidDataException">The file is not a ledger.</exception>
    public static ImportLedger Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return new ImportLedger(path, new Dictionary<string, LedgerEntry>(StringComparer.Ordinal));
        }

        LedgerDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<LedgerDocument>(File.ReadAllText(path), _json);
        }
        catch (JsonException failure)
        {
            throw new InvalidDataException($"{path} is not an import ledger: {failure.Message}", failure);
        }

        if (document?.Format != Format)
        {
            throw new InvalidDataException($"{path} is not an import ledger of the format {Format}.");
        }

        return new ImportLedger(path, new Dictionary<string, LedgerEntry>(document.Entries ?? new Dictionary<string, LedgerEntry>(), StringComparer.Ordinal));
    }

    /// <summary>The entry of a step, or null when no run has completed it.</summary>
    public LedgerEntry? Find(string key)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(key);
        }
    }

    /// <summary>Records a step that succeeded, and writes the ledger.</summary>
    public void Record(string key, LedgerEntry entry)
    {
        lock (_gate)
        {
            _entries[key] = entry;
            Save();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new LedgerDocument { Format = Format, Entries = new SortedDictionary<string, LedgerEntry>(_entries, StringComparer.Ordinal) }, _json));
        File.Move(temporary, _path, overwrite: true);
    }

    private sealed class LedgerDocument
    {
        [JsonPropertyName("format")]
        public string? Format { get; init; }

        [JsonPropertyName("entries")]
        public IDictionary<string, LedgerEntry>? Entries { get; init; }
    }
}
