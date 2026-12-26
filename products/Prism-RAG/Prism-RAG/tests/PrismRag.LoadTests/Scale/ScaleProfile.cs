using System.Globalization;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// How big a scale run is (WP-10.4). <see cref="Full"/> is the plan's scale, for a dedicated scale environment: 100
/// million chunks on each specialised search store, 10,000 workspaces, ingestion workers autoscaled from 1 to 16.
/// <see cref="Local"/> runs the same code at the scale one workstation holds (a million chunks a store, the 10,000
/// workspaces of the tenancy scenario at a smaller corpus); <see cref="Smoke"/> runs every scenario in minutes. The
/// environment variable <c>PRISM_RAG_SCALE_PROFILE</c> names the profile, <c>smoke</c> when unset; the variables of
/// <see cref="FromEnvironment"/> change a profile's sizes and stores.
/// </summary>
public sealed record ScaleProfile
{
    /// <summary>The variable that names the profile.</summary>
    public const string Variable = "PRISM_RAG_SCALE_PROFILE";

    /// <summary>Every store the search and tenancy scenarios can drive.</summary>
    public static IReadOnlyList<string> KnownStores { get; } = ["postgres", "qdrant", "elasticsearch", "opensearch"];

    /// <summary>Minutes on one machine: small corpora, every scenario, every gate reported or enforced as in <see cref="Local"/>.</summary>
    public static ScaleProfile Smoke { get; } = new()
    {
        Name = "smoke",
        Search = ScaleCorpusSpec.Full.Scaled(20_000, workspaces: 200),
        Tenancy = ScaleCorpusSpec.Full.Scaled(10_000, workspaces: 500),
        Stores = ["postgres", "qdrant"],
        Users = 4,
        WarmUp = TimeSpan.FromSeconds(5),
        MeasureFor = TimeSpan.FromSeconds(20),
        LoadWriters = 4,
        LoadBatch = 500,
        IsolationPairs = 50,
        FairnessJobsPerWorkspace = 3,
        FairnessWorkers = 4,
        IngestionRate = 1.5,
        IngestionFor = TimeSpan.FromMinutes(2),
        EmbeddingLatency = TimeSpan.FromSeconds(2),
        IngestionWorkers = (1, 3),
        AutoscaleTarget = 5,
        AutoscaleInterval = TimeSpan.FromSeconds(5),
        AutoscaleCooldown = TimeSpan.FromSeconds(30),
        QueueAgeBound = TimeSpan.FromSeconds(90),
        RelationalWorkspaces = 200,
    };

    /// <summary>
    /// One workstation (32 GB, Docker with 16 GB): 500,000 chunks of 1,024 dimensions over 10,000 workspaces on each store
    /// in turn, the tenancy scenario's 10,000 workspaces over 300,000 chunks, ingestion autoscaled from 1 to 4 in-process
    /// workers for ten minutes.
    /// </summary>
    public static ScaleProfile Local { get; } = new()
    {
        Name = "local",
        Search = ScaleCorpusSpec.Full.Scaled(500_000),
        Tenancy = ScaleCorpusSpec.Full.Scaled(300_000),
        Stores = ["postgres", "qdrant"],
        Users = 8,
        WarmUp = TimeSpan.FromSeconds(30),
        MeasureFor = TimeSpan.FromMinutes(2),
        LoadWriters = 6,
        LoadBatch = 500,
        IsolationPairs = 200,
        FairnessJobsPerWorkspace = 4,
        FairnessWorkers = 8,
        IngestionRate = 1.5,
        IngestionFor = TimeSpan.FromMinutes(10),
        EmbeddingLatency = TimeSpan.FromSeconds(2),
        IngestionWorkers = (1, 4),
        AutoscaleTarget = 10,
        AutoscaleInterval = TimeSpan.FromSeconds(5),
        AutoscaleCooldown = TimeSpan.FromSeconds(30),
        QueueAgeBound = TimeSpan.FromMinutes(2),
        RelationalWorkspaces = 10_000,
    };

    /// <summary>
    /// The plan's scale, on a dedicated environment: 100 million chunks on each specialised store, 10,000 workspaces over
    /// 10 million chunks for tenancy, an hour of ingestion with the deployment's own autoscaler (KEDA) from 1 to 16 workers.
    /// </summary>
    public static ScaleProfile Full { get; } = new()
    {
        Name = "full",
        Search = ScaleCorpusSpec.Full,
        Tenancy = ScaleCorpusSpec.Full.Scaled(10_000_000),
        Stores = ["qdrant", "elasticsearch", "opensearch"],
        Users = 64,
        WarmUp = TimeSpan.FromMinutes(2),
        MeasureFor = TimeSpan.FromMinutes(10),
        LoadWriters = 32,
        LoadBatch = 1_000,
        IsolationPairs = 2_000,
        FairnessJobsPerWorkspace = 4,
        FairnessWorkers = 16,
        IngestionRate = 20,
        IngestionFor = TimeSpan.FromHours(1),
        EmbeddingLatency = TimeSpan.FromMilliseconds(500),
        IngestionWorkers = (1, 16),
        AutoscaleTarget = 20,
        AutoscaleInterval = TimeSpan.FromSeconds(15),
        AutoscaleCooldown = TimeSpan.FromMinutes(5),
        QueueAgeBound = TimeSpan.FromMinutes(5),
        RelationalWorkspaces = 10_000,
        SettleLimit = TimeSpan.FromHours(6),
    };

    /// <summary>The profile's name.</summary>
    public required string Name { get; init; }

    /// <summary>The corpus of the search scenario, written to each store.</summary>
    public required ScaleCorpusSpec Search { get; init; }

    /// <summary>The corpus of the tenancy scenario: its workspaces are the 10,000 of NFR-SCALE-005.</summary>
    public required ScaleCorpusSpec Tenancy { get; init; }

    /// <summary>The stores the search and tenancy scenarios drive, one after the other.</summary>
    public required IReadOnlyList<string> Stores { get; init; }

    /// <summary>Concurrent users of the search scenario.</summary>
    public required int Users { get; init; }

    /// <summary>How long the searches run before they are measured.</summary>
    public required TimeSpan WarmUp { get; init; }

    /// <summary>How long the searches are measured.</summary>
    public required TimeSpan MeasureFor { get; init; }

    /// <summary>Concurrent writers of a store's load.</summary>
    public required int LoadWriters { get; init; }

    /// <summary>Records in each write.</summary>
    public required int LoadBatch { get; init; }

    /// <summary>The workspace pairs the isolation sample tries.</summary>
    public required int IsolationPairs { get; init; }

    /// <summary>The jobs each workspace queues in the fairness simulation.</summary>
    public required int FairnessJobsPerWorkspace { get; init; }

    /// <summary>The workers that lease them.</summary>
    public required int FairnessWorkers { get; init; }

    /// <summary>The documents a second the ingestion scenario uploads.</summary>
    public required double IngestionRate { get; init; }

    /// <summary>How long it uploads them.</summary>
    public required TimeSpan IngestionFor { get; init; }

    /// <summary>
    /// The simulated embedding provider's time a request: what bounds one worker's ingestion, as a real provider's does, so
    /// that more workers ingest more even where they share one machine's processors.
    /// </summary>
    public required TimeSpan EmbeddingLatency { get; init; }

    /// <summary>The fewest and most ingestion workers the autoscaler runs.</summary>
    public required (int Minimum, int Maximum) IngestionWorkers { get; init; }

    /// <summary>The ingestion jobs each worker is meant to have, as KEDA's <c>targetQueryValue</c>.</summary>
    public required int AutoscaleTarget { get; init; }

    /// <summary>How often the autoscaler reads the queue, as KEDA's <c>pollingInterval</c>.</summary>
    public required TimeSpan AutoscaleInterval { get; init; }

    /// <summary>How long the queue must ask for fewer workers before the autoscaler removes one.</summary>
    public required TimeSpan AutoscaleCooldown { get; init; }

    /// <summary>The oldest ready ingestion job's age that the run must stay within once the workers have scaled.</summary>
    public required TimeSpan QueueAgeBound { get; init; }

    /// <summary>The workspaces the tenancy scenario makes through the API, for the relational store's objects.</summary>
    public required int RelationalWorkspaces { get; init; }

    /// <summary>Whether a store's collection that holds the corpus already is searched as it is (<c>PRISM_RAG_SCALE_REUSE=1</c>).</summary>
    public bool Reuse { get; init; }

    /// <summary>Settings of the store's plugin for the run (<c>PRISM_RAG_SCALE_SETTINGS</c>, such as <c>HnswM=24;Shards=4</c>).</summary>
    public IReadOnlyDictionary<string, string> StoreSettings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>How long the run waits for a store's background indexing before it searches (<c>PRISM_RAG_SCALE_SETTLE_MINUTES</c>).</summary>
    public TimeSpan SettleLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>The memory limit of a store's container, in GiB (<c>PRISM_RAG_SCALE_MEMORY_GB</c>).</summary>
    public int StoreMemoryGiB { get; init; } = 6;

    /// <summary>
    /// The profile the environment names, changed by <c>PRISM_RAG_SCALE_CHUNKS</c> (the search corpus's chunks),
    /// <c>PRISM_RAG_SCALE_TENANCY_CHUNKS</c>, <c>PRISM_RAG_SCALE_WORKSPACES</c> (both corpora's workspaces),
    /// <c>PRISM_RAG_SCALE_STORES</c> (comma-separated), <c>PRISM_RAG_SCALE_REUSE</c>, <c>PRISM_RAG_SCALE_SETTINGS</c> and
    /// <c>PRISM_RAG_SCALE_MEMORY_GB</c>.
    /// </summary>
    public static ScaleProfile FromEnvironment() => Named(Environment.GetEnvironmentVariable(Variable)).With(Environment.GetEnvironmentVariable);

    /// <summary>The profile of the name given; <see cref="Smoke"/> for none.</summary>
    /// <exception cref="ArgumentException">The name is not a profile.</exception>
    public static ScaleProfile Named(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        null or "" or "SMOKE" => Smoke,
        "LOCAL" => Local,
        "FULL" => Full,
        _ => throw new ArgumentException($"The scale profile is smoke, local or full, not '{name}'.", nameof(name)),
    };

    /// <summary>The profile changed by the variables <paramref name="read"/> returns.</summary>
    /// <exception cref="ArgumentException">A variable's value cannot be read.</exception>
    public ScaleProfile With(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var profile = this;
        var workspaces = Number(read, "PRISM_RAG_SCALE_WORKSPACES");
        if (Number(read, "PRISM_RAG_SCALE_CHUNKS") is not null || workspaces is not null)
        {
            profile = profile with { Search = profile.Search.Scaled(Number(read, "PRISM_RAG_SCALE_CHUNKS") ?? profile.Search.Chunks, (int?)workspaces) };
        }

        if (Number(read, "PRISM_RAG_SCALE_TENANCY_CHUNKS") is not null || workspaces is not null)
        {
            profile = profile with { Tenancy = profile.Tenancy.Scaled(Number(read, "PRISM_RAG_SCALE_TENANCY_CHUNKS") ?? profile.Tenancy.Chunks, (int?)workspaces) };
        }

        if (read("PRISM_RAG_SCALE_STORES") is { Length: > 0 } stores)
        {
            var list = stores.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(store => KnownStores.FirstOrDefault(known => string.Equals(known, store, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"PRISM_RAG_SCALE_STORES names '{store}'; the stores are {string.Join(", ", KnownStores)}.", nameof(read)))
                .ToList();
            profile = profile with { Stores = list };
        }

        if (read("PRISM_RAG_SCALE_SETTINGS") is { Length: > 0 } settings)
        {
            profile = profile with
            {
                StoreSettings = settings.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(pair => pair.Split('=', 2, StringSplitOptions.TrimEntries))
                    .ToDictionary(
                        pair => pair.Length == 2 && pair[0].Length > 0 ? pair[0] : throw new ArgumentException($"PRISM_RAG_SCALE_SETTINGS holds '{string.Join('=', pair)}'; each setting is Name=value.", nameof(read)),
                        pair => pair[1],
                        StringComparer.Ordinal),
            };
        }

        if (Number(read, "PRISM_RAG_SCALE_SETTLE_MINUTES") is { } settle)
        {
            profile = profile with { SettleLimit = TimeSpan.FromMinutes(settle) };
        }

        if (Number(read, "PRISM_RAG_SCALE_MEMORY_GB") is { } memory)
        {
            profile = profile with { StoreMemoryGiB = (int)memory };
        }

        return profile with { Reuse = read("PRISM_RAG_SCALE_REUSE") is "1" or "true" or "TRUE" or "True" };
    }

    /// <summary>
    /// A report of a scenario of this profile, written beside the load runs' as <c>artifacts/perf/scale-&lt;profile&gt;</c>.
    /// The gates of <paramref name="reported"/> are reported, not enforced.
    /// </summary>
    public LoadReport Report(string scenario, params NfrGate[] reported) =>
        new(scenario, LoadProfile.Smoke.Renamed("scale-" + Name).Reporting(reported));

    private static long? Number(Func<string, string?> read, string variable) => read(variable) switch
    {
        null or "" => null,
        var text when long.TryParse(text.Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 => value,
        var text => throw new ArgumentException($"{variable} is a positive whole number, not '{text}'.", nameof(read)),
    };
}
