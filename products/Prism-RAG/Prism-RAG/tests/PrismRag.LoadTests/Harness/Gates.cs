using System.Globalization;

namespace PrismRag.LoadTests.Harness;

/// <summary>Whether a measured value must stay at or below the threshold, or reach it.</summary>
public enum GateComparison
{
    /// <summary>The value passes at or below the threshold.</summary>
    AtMost,

    /// <summary>The value passes at or above the threshold.</summary>
    AtLeast,
}

/// <summary>A target of the product's non-functional requirements as a run measures it.</summary>
/// <param name="Requirement">The requirement, such as <c>NFR-PERF-001</c>.</param>
/// <param name="Name">What is measured, unique among the gates.</param>
/// <param name="Comparison">How the value is held to the threshold.</param>
/// <param name="Threshold">The target.</param>
/// <param name="Unit">The unit of the value.</param>
public sealed record NfrGate(string Requirement, string Name, GateComparison Comparison, double Threshold, string Unit)
{
    /// <summary>Whether the value meets the target; a value not measured does not.</summary>
    public bool Passes(double measured) => !double.IsNaN(measured) && (Comparison == GateComparison.AtMost ? measured <= Threshold : measured >= Threshold);

    /// <summary>The target as a person reads it.</summary>
    public string Target => string.Create(CultureInfo.InvariantCulture, $"{(Comparison == GateComparison.AtMost ? "≤" : "≥")} {Threshold:0.###} {Unit}");
}

/// <summary>
/// Every gate of WP-9.9's test table, at the target of product document 03. A gate one machine cannot show (linear
/// scale across hosts, a thousand streams on one host of the reference size) is reported, not enforced, by the smoke
/// profile; see <see cref="LoadProfile.Enforces"/>.
/// </summary>
public static class Gates
{
    /// <summary>Hybrid retrieval, 64 candidates, no reranker: median.</summary>
    public static NfrGate RetrievalP50 { get; } = new("NFR-PERF-001", "retrieval p50", GateComparison.AtMost, 150, "ms");

    /// <summary>Hybrid retrieval: 95th percentile.</summary>
    public static NfrGate RetrievalP95 { get; } = new("NFR-PERF-001", "retrieval p95", GateComparison.AtMost, 400, "ms");

    /// <summary>Hybrid retrieval: 99th percentile.</summary>
    public static NfrGate RetrievalP99 { get; } = new("NFR-PERF-001", "retrieval p99", GateComparison.AtMost, 800, "ms");

    /// <summary>The platform's time from the question to the model's request, for an answer: 95th percentile.</summary>
    public static NfrGate ChatOverheadP95 { get; } = new("NFR-PERF-002", "chat overhead before the model p95", GateComparison.AtMost, 600, "ms");

    /// <summary>Time to the first token at the client with a model whose first token takes 800 ms: 95th percentile.</summary>
    public static NfrGate TimeToFirstTokenP95 { get; } = new("NFR-PERF-003", "time to first token p95", GateComparison.AtMost, 2_500, "ms");

    /// <summary>What the relay adds to each token, from the model's write to the client's read: 95th percentile.</summary>
    public static NfrGate RelayOverheadP95 { get; } = new("NFR-PERF-004", "relay overhead per token p95", GateComparison.AtMost, 5, "ms");

    /// <summary>
    /// An answer's first content event at the client after the model's first token (RAG-PERF-6): 95th percentile. The
    /// relay's delay on the first token, which the marker buffer may hold back.
    /// </summary>
    public static NfrGate AnswerFirstTokenP95 { get; } = new("RAG-PERF-6", "answer first token after the model p95", GateComparison.AtMost, 300, "ms");

    /// <summary>
    /// What one correction round of <c>corrective</c> adds (RAG-PERF-7), against its allowance: the latency of two model
    /// calls and one hybrid retrieval. Read as L08, section 11 reads it: the round (a rewrite, a second retrieval, and the
    /// grading of the new passages) is measured against <c>corrective</c> that grades once and stops. At most 1 passes.
    /// </summary>
    public static NfrGate CorrectiveRoundAgainstAllowance { get; } = new("RAG-PERF-7", "corrective round added p95 against two model calls and a retrieval", GateComparison.AtMost, 1, "of allowance");

    /// <summary>Management API (CRUD): 95th percentile.</summary>
    public static NfrGate ManagementP95 { get; } = new("NFR-PERF-005", "management API p95", GateComparison.AtMost, 200, "ms");

    /// <summary>Text PDF ingestion on one worker, embedding latency excluded.</summary>
    public static NfrGate IngestionTextPagesPerMinute { get; } = new("NFR-PERF-010", "text PDF ingestion", GateComparison.AtLeast, 60, "pages/min");

    /// <summary>API throughput with n hosts against n times one host.</summary>
    public static NfrGate ApiScaleEfficiency { get; } = new("NFR-SCALE-001", "API scale efficiency", GateComparison.AtLeast, 0.85, "of linear");

    /// <summary>Queue drain rate with n workers against n times one worker.</summary>
    public static NfrGate WorkerScaleEfficiency { get; } = new("NFR-SCALE-002", "worker scale efficiency", GateComparison.AtLeast, 0.80, "of linear");

    /// <summary>Concurrent streams one API host holds open.</summary>
    public static NfrGate StreamsPerHost { get; } = new("NFR-SCALE-006", "open streams per host", GateComparison.AtLeast, 1_000, "streams");

    /// <summary>The share of the run's streams that stayed open to their end.</summary>
    public static NfrGate StreamsHeld { get; } = new("NFR-SCALE-006", "streams held to the end", GateComparison.AtLeast, 1, "of opened");

    /// <summary>Under saturation, the smallest workspace's share of the work against 1/(2N).</summary>
    public static NfrGate FairShare { get; } = new("NFR-SCALE-008", "smallest share against 1/(2N)", GateComparison.AtLeast, 1, "×");

    /// <summary>Server errors under a 10× burst.</summary>
    public static NfrGate BurstServerErrors { get; } = new("NFR-SCALE-009", "server errors under burst", GateComparison.AtMost, 0, "responses");

    /// <summary>The share of refusals under a burst that carry <c>Retry-After</c>.</summary>
    public static NfrGate BurstRetryAfter { get; } = new("NFR-SCALE-009", "429 with Retry-After", GateComparison.AtLeast, 1, "of 429");

    /// <summary>A host's peak memory under a burst against its limit.</summary>
    public static NfrGate BurstMemory { get; } = new("NFR-SCALE-009", "peak memory against the limit", GateComparison.AtMost, 1, "of limit");

    /// <summary>The growth of a host's memory over a soak, after its warm-up, against its median.</summary>
    public static NfrGate SoakMemoryGrowth { get; } = new("Soak", "memory growth", GateComparison.AtMost, 0.10, "of median");

    /// <summary>The growth of a host's handles over a soak, after its warm-up, against its median.</summary>
    public static NfrGate SoakHandleGrowth { get; } = new("Soak", "handle growth", GateComparison.AtMost, 0.10, "of median");

    /// <summary>The error budget of a soak: failed requests against all.</summary>
    public static NfrGate SoakErrorRate { get; } = new("Soak", "error rate", GateComparison.AtMost, 0.001, "of requests");

    /// <summary>Hybrid retrieval on a specialised store at 100 million chunks: the median, within 2x NFR-PERF-001's (WP-10.4).</summary>
    public static NfrGate ScaleRetrievalP50 { get; } = new("NFR-SCALE-003", "scale retrieval p50", GateComparison.AtMost, 2 * 150, "ms");

    /// <summary>Hybrid retrieval at scale: 95th percentile, within 2x NFR-PERF-001's.</summary>
    public static NfrGate ScaleRetrievalP95 { get; } = new("NFR-SCALE-003", "scale retrieval p95", GateComparison.AtMost, 2 * 400, "ms");

    /// <summary>Hybrid retrieval at scale: 99th percentile, within 2x NFR-PERF-001's.</summary>
    public static NfrGate ScaleRetrievalP99 { get; } = new("NFR-SCALE-003", "scale retrieval p99", GateComparison.AtMost, 2 * 800, "ms");

    /// <summary>The store's infrastructure objects (tables, indexes, collections, shards) added by every workspace after the first.</summary>
    public static NfrGate TenancyObjectGrowth { get; } = new("NFR-SCALE-005", "objects added by workspaces", GateComparison.AtMost, 0, "objects");

    /// <summary>The share of the isolation sample's attempts that returned or read another workspace's record.</summary>
    public static NfrGate TenancyIsolationLeaks { get; } = new("NFR-SEC-001", "records of another workspace", GateComparison.AtMost, 0, "records");

    /// <summary>Under saturation with every workspace of the deployment active, the smallest share against 1/(2N).</summary>
    public static NfrGate TenancyFairShare { get; } = new("NFR-SCALE-008", "smallest share at full tenancy against 1/(2N)", GateComparison.AtLeast, 1, "×");

    /// <summary>The oldest ready ingestion job's age, once the autoscaler has had its time to act, under sustained ingestion.</summary>
    public static NfrGate IngestionQueueAge { get; } = new("NFR-SCALE-002", "oldest ingestion job under sustained load", GateComparison.AtMost, 120, "s");

    /// <summary>The most ingestion workers the autoscaler ran, which must be more than one for the scenario to show anything.</summary>
    public static NfrGate IngestionScaledOut { get; } = new("NFR-SCALE-002", "ingestion workers scaled out to", GateComparison.AtLeast, 2, "workers");

    /// <summary>The documents of a sustained ingestion that failed or were not ingested by the end.</summary>
    public static NfrGate IngestionLost { get; } = new("NFR-AVAIL-003", "documents not ingested", GateComparison.AtMost, 0, "documents");

    /// <summary>Every gate.</summary>
    public static IReadOnlyList<NfrGate> All { get; } =
    [
        RetrievalP50, RetrievalP95, RetrievalP99, ChatOverheadP95, TimeToFirstTokenP95, RelayOverheadP95, AnswerFirstTokenP95,
        CorrectiveRoundAgainstAllowance, ManagementP95,
        IngestionTextPagesPerMinute, ApiScaleEfficiency, WorkerScaleEfficiency, StreamsPerHost, StreamsHeld, FairShare,
        BurstServerErrors, BurstRetryAfter, BurstMemory, SoakMemoryGrowth, SoakHandleGrowth, SoakErrorRate,
        ScaleRetrievalP50, ScaleRetrievalP95, ScaleRetrievalP99, TenancyObjectGrowth, TenancyIsolationLeaks, TenancyFairShare,
        IngestionQueueAge, IngestionScaledOut, IngestionLost,
    ];
}

/// <summary>The figures the gates of scale and fairness are computed from.</summary>
public static class Measures
{
    /// <summary>
    /// The worst efficiency over the sizes measured: the throughput of n replicas against n times that of one
    /// (NFR-SCALE-001 and 002 ask for linear within 15 % and 20 %).
    /// </summary>
    /// <param name="throughputs">The replicas and the throughput measured with them; one replica first.</param>
    public static double ScaleEfficiency(IReadOnlyList<(int Replicas, double Throughput)> throughputs)
    {
        ArgumentNullException.ThrowIfNull(throughputs);
        var one = throughputs.Single(point => point.Replicas == 1).Throughput;
        return throughputs.Where(point => point.Replicas > 1).Select(point => point.Throughput / (point.Replicas * one)).DefaultIfEmpty(1).Min();
    }

    /// <summary>
    /// The smallest share of the work done for a workspace, against 1/(2N) for N active workspaces (NFR-SCALE-008): 1 or
    /// more passes.
    /// </summary>
    /// <param name="completedPerWorkspace">The work done for each active workspace in the window.</param>
    public static double FairShare(IReadOnlyList<int> completedPerWorkspace)
    {
        ArgumentNullException.ThrowIfNull(completedPerWorkspace);
        var total = completedPerWorkspace.Sum();
        return total == 0 ? 0 : (double)completedPerWorkspace.Min() / total * 2 * completedPerWorkspace.Count;
    }
}
