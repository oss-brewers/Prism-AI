namespace PrismRag.LoadTests.Harness;

/// <summary>
/// How big a run is. <see cref="Weekly"/> and <see cref="Release"/> are the plan's scale, for the scheduled pipelines on
/// the scale profile (design 10 §9 and §10); <see cref="Smoke"/> runs every scenario in minutes on one machine, with the
/// same code and the same gates, but for those one machine cannot show, which it reports without enforcing. The
/// environment variable <c>PRISM_RAG_LOAD_PROFILE</c> names the profile, <c>smoke</c> when unset.
/// </summary>
public sealed record LoadProfile
{
    /// <summary>The variable that names the profile.</summary>
    public const string Variable = "PRISM_RAG_LOAD_PROFILE";

    /// <summary>The variable that shortens or lengthens the soak, as a time span (<c>02:00:00</c>).</summary>
    public const string SoakVariable = "PRISM_RAG_LOAD_SOAK";

    /// <summary>The variable that names another single-workspace corpus: <c>r1</c> or <c>postgres-scale</c>.</summary>
    public const string CorpusVariable = "PRISM_RAG_LOAD_CORPUS";

    private IReadOnlySet<NfrGate> _reported = new HashSet<NfrGate>();

    /// <summary>One machine, minutes: a few hundred documents, short phases, two replicas at most.</summary>
    public static LoadProfile Smoke { get; } = new()
    {
        Name = "smoke",
        Corpus = ReferenceCorpusSpec.Reference.Scaled(documents: 150, chunksPerDocument: 24),
        Tenants = ReferenceCorpusSpec.MultiTenant.Scaled(documents: 12, chunksPerDocument: 8, workspaces: 4),
        WarmUp = TimeSpan.FromSeconds(5),
        MeasureFor = TimeSpan.FromSeconds(30),
        Users = 8,
        Streams = 100,
        StreamHold = TimeSpan.FromSeconds(20),
        ApiReplicas = [1, 2],
        WorkerReplicas = [1, 2],
        ScaleDocuments = 40,
        ThroughputPdfs = 4,
        ThroughputPages = 30,
        BurstBase = 5,
        SoakDuration = TimeSpan.FromMinutes(5),
        SoakSample = TimeSpan.FromSeconds(10),
        _reported = new HashSet<NfrGate> { Gates.ApiScaleEfficiency, Gates.WorkerScaleEfficiency, Gates.StreamsPerHost },
    };

    /// <summary>The weekly run on the scale profile: the reference corpus, a thousand streams, a soak of an hour.</summary>
    public static LoadProfile Weekly { get; } = new()
    {
        Name = "weekly",
        Corpus = ReferenceCorpusSpec.Reference,
        Tenants = ReferenceCorpusSpec.MultiTenant,
        WarmUp = TimeSpan.FromMinutes(1),
        MeasureFor = TimeSpan.FromMinutes(10),
        Users = 64,
        Streams = 1_000,
        StreamHold = TimeSpan.FromMinutes(2),
        ApiReplicas = [1, 2, 4, 8],
        WorkerReplicas = [1, 2, 4, 8, 16],
        ScaleDocuments = 2_000,
        ThroughputPdfs = 20,
        ThroughputPages = 100,
        BurstBase = 50,
        SoakDuration = TimeSpan.FromHours(1),
        SoakSample = TimeSpan.FromMinutes(1),
    };

    /// <summary>The pre-release run: the weekly run with the 72-hour soak.</summary>
    public static LoadProfile Release { get; } = Weekly with { Name = "release", SoakDuration = TimeSpan.FromHours(72), SoakSample = TimeSpan.FromMinutes(5) };

    /// <summary>The profile's name.</summary>
    public required string Name { get; init; }

    /// <summary>The single-workspace corpus of retrieval, chat and the soak.</summary>
    public required ReferenceCorpusSpec Corpus { get; init; }

    /// <summary>The multi-tenant corpus of the fairness scenario.</summary>
    public required ReferenceCorpusSpec Tenants { get; init; }

    /// <summary>How long a phase runs before it is measured.</summary>
    public required TimeSpan WarmUp { get; init; }

    /// <summary>How long a phase is measured.</summary>
    public required TimeSpan MeasureFor { get; init; }

    /// <summary>Concurrent users of a closed-loop phase.</summary>
    public required int Users { get; init; }

    /// <summary>Concurrent streams of the streams scenario.</summary>
    public required int Streams { get; init; }

    /// <summary>How long the streams scenario's model keeps each stream open.</summary>
    public required TimeSpan StreamHold { get; init; }

    /// <summary>The API host counts of the horizontal-scale scenario.</summary>
    public required IReadOnlyList<int> ApiReplicas { get; init; }

    /// <summary>The worker counts of the horizontal-scale scenario.</summary>
    public required IReadOnlyList<int> WorkerReplicas { get; init; }

    /// <summary>The backlog each worker count of the horizontal-scale scenario drains.</summary>
    public required int ScaleDocuments { get; init; }

    /// <summary>The text PDFs of the ingestion throughput.</summary>
    public required int ThroughputPdfs { get; init; }

    /// <summary>The pages of each of them.</summary>
    public required int ThroughputPages { get; init; }

    /// <summary>The steady request rate, a second, that the burst multiplies.</summary>
    public required int BurstBase { get; init; }

    /// <summary>The burst's multiple of the steady rate (NFR-SCALE-009).</summary>
    public int BurstFactor { get; init; } = 10;

    /// <summary>The simulated model's time to its first token (NFR-PERF-003).</summary>
    public TimeSpan ModelFirstToken { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>The simulated model's time between tokens.</summary>
    public TimeSpan ModelTokenInterval { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// The simulated model's time for an embedding request: none by default, as NFR-PERF-010 excludes embedding latency;
    /// the scale run's sustained ingestion gives it a provider's, which bounds what one worker ingests (WP-10.4).
    /// </summary>
    public TimeSpan ModelEmbeddingLatency { get; init; } = TimeSpan.Zero;

    /// <summary>The tokens of each simulated answer.</summary>
    public int ModelTokens { get; init; } = 40;

    /// <summary>How long the soak runs.</summary>
    public required TimeSpan SoakDuration { get; init; }

    /// <summary>How often the soak samples the hosts' memory and handles.</summary>
    public required TimeSpan SoakSample { get; init; }

    /// <summary>
    /// The variable GitHub Actions sets on its runners: <c>github-hosted</c> on the shared machines of GitHub, and
    /// <c>self-hosted</c> on one's own.
    /// </summary>
    public const string RunnerVariable = "RUNNER_ENVIRONMENT";

    /// <summary>
    /// The profile the environment names, with its soak as <see cref="SoakVariable"/> sets it and its corpus as
    /// <see cref="CorpusVariable"/> names it. On a shared machine (<see cref="RunnerVariable"/>) the speed targets are
    /// reported, not enforced.
    /// </summary>
    public static LoadProfile FromEnvironment()
    {
        var profile = Named(Environment.GetEnvironmentVariable(Variable));
        if (Environment.GetEnvironmentVariable(CorpusVariable) is { Length: > 0 } corpus)
        {
            profile = profile.WithCorpus(ReferenceCorpusSpec.Named(corpus));
        }

        profile = profile.OnRunner(Environment.GetEnvironmentVariable(RunnerVariable));
        return TimeSpan.TryParse(Environment.GetEnvironmentVariable(SoakVariable), System.Globalization.CultureInfo.InvariantCulture, out var soak) ? profile.WithSoak(soak) : profile;
    }

    /// <summary>The profile of the name given; <see cref="Smoke"/> for none.</summary>
    /// <exception cref="ArgumentException">The name is not a profile.</exception>
    public static LoadProfile Named(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        null or "" or "SMOKE" => Smoke,
        "WEEKLY" => Weekly,
        "RELEASE" => Release,
        _ => throw new ArgumentException($"The load profile is smoke, weekly or release, not '{name}'.", nameof(name)),
    };

    /// <summary>The profile with another single-workspace corpus.</summary>
    public LoadProfile WithCorpus(ReferenceCorpusSpec corpus) => this with { Corpus = corpus };

    /// <summary>
    /// The profile on a runner of the kind given: on GitHub's shared machines the speed targets (NFR-PERF, RAG-PERF) are reported,
    /// not enforced, since how fast such a machine is changes from run to run (D-R1-77). What does not depend on its speed
    /// stays enforced, such as the errors under a burst, the fair share and the growth of memory.
    /// </summary>
    /// <param name="environment">The value of <see cref="RunnerVariable"/>; null elsewhere than on GitHub Actions.</param>
    public LoadProfile OnRunner(string? environment) => string.Equals(environment, "github-hosted", StringComparison.Ordinal)
        ? this with { _reported = Gates.All.Where(gate => !Enforces(gate) || IsSpeedTarget(gate)).ToHashSet() }
        : this;

    /// <summary>Whether a gate is a speed target: the platform's NFR-PERF or the suite's RAG-PERF requirements.</summary>
    public static bool IsSpeedTarget(NfrGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return gate.Requirement.StartsWith("NFR-PERF-", StringComparison.Ordinal) || gate.Requirement.StartsWith("RAG-PERF-", StringComparison.Ordinal);
    }

    /// <summary>The profile with another soak duration.</summary>
    public LoadProfile WithSoak(TimeSpan duration) => this with { SoakDuration = duration };

    /// <summary>The profile under another name, whose reports go to a folder of that name.</summary>
    public LoadProfile Renamed(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return this with { Name = name };
    }

    /// <summary>The profile with the gates given reported, not enforced, and every other gate enforced.</summary>
    public LoadProfile Reporting(params NfrGate[] gates)
    {
        ArgumentNullException.ThrowIfNull(gates);
        return this with { _reported = gates.ToHashSet() };
    }

    /// <summary>Whether a gate this profile fails fails the run, or is only reported.</summary>
    public bool Enforces(NfrGate gate) => !_reported.Contains(gate);
}
