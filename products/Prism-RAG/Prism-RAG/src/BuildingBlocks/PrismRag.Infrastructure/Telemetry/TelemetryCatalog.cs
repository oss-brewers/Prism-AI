namespace PrismRag.Infrastructure.Telemetry;

/// <summary>The kind of a metric instrument, as OpenTelemetry names it.</summary>
public enum InstrumentKind
{
    /// <summary>A sum that only grows.</summary>
    Counter,

    /// <summary>A distribution of recorded values.</summary>
    Histogram,

    /// <summary>A value observed when the metrics are collected.</summary>
    Gauge,
}

/// <summary>A source of spans the hosts listen to.</summary>
/// <param name="Name">The source's name; a name ending in <c>*</c> stands for every source with that prefix.</param>
/// <param name="Description">What its spans cover.</param>
public sealed record TelemetrySourceEntry(string Name, string Description);

/// <summary>A metric instrument the hosts emit (NFR-OBS-004).</summary>
/// <param name="Meter">The meter that creates it.</param>
/// <param name="Name">The instrument's name, as OpenTelemetry exports it.</param>
/// <param name="Kind">What kind of instrument it is.</param>
/// <param name="Unit">Its unit, in UCUM as OpenTelemetry writes it.</param>
/// <param name="Description">What it measures.</param>
/// <param name="Attributes">The attributes its measurements carry.</param>
/// <param name="Conditional">
/// True when it is measured only in a condition the end-to-end suite does not create on purpose: a dropped usage record, a
/// provider circuit, a secret store that is not the in-memory one, the corrective strategy, an answer's check. Its meter is
/// still checked.
/// </param>
public sealed record TelemetryInstrument(string Meter, string Name, InstrumentKind Kind, string Unit, string Description, IReadOnlyList<string> Attributes, bool Conditional = false)
{
    /// <summary>
    /// The name a Prometheus-compatible store gives it after the collector's translation: dots become underscores, the
    /// unit is appended (seconds, bytes, ratio), and a counter ends in <c>_total</c>. A histogram's series add
    /// <c>_bucket</c>, <c>_sum</c> and <c>_count</c> to it.
    /// </summary>
    public string PrometheusName
    {
        get
        {
            var name = Name.Replace('.', '_');
            var unit = Unit switch
            {
                "s" => "_seconds",
                "ms" => "_milliseconds",
                "By" => "_bytes",
                "1" => "_ratio",
                _ => string.Empty,
            };
            if (unit.Length > 0 && !name.EndsWith(unit, StringComparison.Ordinal))
            {
                name += unit;
            }

            return Kind == InstrumentKind.Counter ? name + "_total" : name;
        }
    }
}

/// <summary>
/// The activity sources and meters of Prism-RAG, and the instruments each meter emits (design document 07, section 7.1;
/// NFR-OBS-004). The dashboards and alert rules under <c>deploy/observability</c> query these instruments only, the
/// telemetry reference of the documentation lists them, and a test of the end-to-end suite checks that each is emitted.
/// </summary>
public static class TelemetryCatalog
{
    /// <summary>The meter of ASP.NET Core's request metrics.</summary>
    public const string AspNetCoreMeter = "Microsoft.AspNetCore.Hosting";

    /// <summary>The meter, and source, of the model gateway: its own instruments and the generative-AI ones of <c>Microsoft.Extensions.AI</c>.</summary>
    public const string GatewayMeter = "Prism.Gateway";

    /// <summary>The meter of the job queues and workers.</summary>
    public const string JobsMeter = "Prism.Rag.Jobs";

    /// <summary>The meter, and source, of retrieval.</summary>
    public const string RetrievalMeter = "Prism.Rag.Retrieval";

    /// <summary>The meter of workflow runs: ingestion pipelines, agents and canvas workflows.</summary>
    public const string RunsMeter = "Prism.Rag.Runs";

    /// <summary>The meter of a host's own resources.</summary>
    public const string HostMeter = "Prism.Rag.Host";

    /// <summary>The meter of the model providers' circuits.</summary>
    public const string ResilienceMeter = "Prism.Rag.Resilience";

    /// <summary>The meter of the Data Protection secret store, a plugin's.</summary>
    public const string SecretsMeter = "Prism.Rag.Plugin.secrets.dataprotection";

    /// <summary>The sources of the spans the hosts record.</summary>
    public static IReadOnlyList<TelemetrySourceEntry> Sources { get; } =
    [
        new("Microsoft.AspNetCore", "Each request the API answers, with its route and status."),
        new("System.Net.Http", "Each outbound call, its address without the query's values and a credential in the path."),
        new("Prism.Rag.Dispatching", "Each command and query a request or a job sends, with its kind and the code of a failure."),
        new("Prism.Rag.Messaging", "Each integration event a consumer handles, continuing the trace of the change that raised it."),
        new("Prism.Rag.Jobs", "Each job a worker runs, continuing the trace of the request that queued it."),
        new(RunsMeter, "Each stage of an ingestion run, continuing the trace of what started the run on whichever replica executes it."),
        new("Prism.Rag.Retrieval", "Each retrieval, with the datasets searched and the number of results."),
        new("Prism.Rag.Conversations", "Each chat turn of an assistant."),
        new("Prism.Rag.Agents", "Each agent invocation, after the generative-AI conventions."),
        new(GatewayMeter, "Each model call, through Prism Gateway (prism.gateway.call), after the generative-AI conventions: operation, model, connection, feature and lane; the call continues the trace of the work that made it."),
        new("Prism.Rag.Plugin.*", "The spans of a plugin, under its id."),
    ];

    /// <summary>Every instrument the hosts emit.</summary>
    public static IReadOnlyList<TelemetryInstrument> Instruments { get; } =
    [
        new(AspNetCoreMeter, "http.server.request.duration", InstrumentKind.Histogram, "s", "The duration of each request, by route, method and status: rate, latency and errors per endpoint.", ["http.route", "http.request.method", "http.response.status_code", "error.type"]),
        new(JobsMeter, "prism.rag.jobs.queue.depth", InstrumentKind.Gauge, "{job}", "Jobs ready to be leased, by queue.", ["queue"]),
        new(JobsMeter, "prism.rag.jobs.queue.age", InstrumentKind.Gauge, "s", "How long the oldest ready job of a queue has waited.", ["queue"]),
        new(JobsMeter, "prism.rag.jobs.queue.dead", InstrumentKind.Gauge, "{job}", "Jobs set aside as dead letters, by queue.", ["queue"]),
        new(JobsMeter, "prism.rag.jobs.duration", InstrumentKind.Histogram, "s", "How long a job ran, by queue, type and outcome.", ["queue", "job_type", "outcome"]),
        new(JobsMeter, "prism.rag.jobs.outcomes", InstrumentKind.Counter, "{job}", "Jobs that ended, by queue, type and outcome.", ["queue", "job_type", "outcome"]),
        new(RunsMeter, "prism.rag.runs.node.duration", InstrumentKind.Histogram, "s", "How long a node of a run took, by its type and outcome: the duration of each ingestion stage.", ["node_type", "outcome"]),
        new(RunsMeter, "prism.rag.runs.ended", InstrumentKind.Counter, "{run}", "Runs that came to rest, by kind and status.", ["kind", "status"]),
        new(RunsMeter, "prism.rag.runs.duration", InstrumentKind.Histogram, "s", "How long a run took from its start to its rest, by kind and status.", ["kind", "status"]),
        new(GatewayMeter, "prism.gateway.model.tokens", InstrumentKind.Counter, "{token}", "The tokens of each model call as the provider reported them, by operation, model, connection, feature, lane and type.", ["gen_ai.operation.name", "gen_ai.request.model", "prism.gateway.connection", "prism.gateway.feature", "prism.gateway.lane", "prism.gateway.token.type"]),
        new(GatewayMeter, "prism.gateway.call.overhead", InstrumentKind.Histogram, "s", "The time of each model call spent in the gateway and not in the provider; its count is the calls.", ["gen_ai.operation.name", "gen_ai.request.model", "prism.gateway.connection", "prism.gateway.feature", "prism.gateway.lane"]),
        new(GatewayMeter, "prism.gateway.model.errors", InstrumentKind.Counter, "{attempt}", "Failed attempts of model calls, by the gateway's error code.", ["error.type"], Conditional: true),
        new(GatewayMeter, "prism.gateway.usage.dropped", InstrumentKind.Counter, "{record}", "Usage records the gateway dropped because its ledger could not keep up.", [], Conditional: true),
        new(RetrievalMeter, "prism.rag.retrieval.duration", InstrumentKind.Histogram, "ms", "How long a retrieval took, from the question to the page of results.", []),
        new(RetrievalMeter, "prism.rag.retrieval.step.duration", InstrumentKind.Histogram, "ms", "How long a step of the retrieval pipeline took, without the steps after it.", ["step"]),
        new(RetrievalMeter, "prism.rag.retrieval.candidates", InstrumentKind.Histogram, "{chunk}", "How many candidates recall found.", []),
        new(RetrievalMeter, "prism.rag.retrieval.results", InstrumentKind.Histogram, "{chunk}", "How many results a retrieval returned: its hits.", []),
        new(RetrievalMeter, "prism.rag.retrieval.empty", InstrumentKind.Counter, "{retrieval}", "Retrievals that returned no result.", []),
        new(RetrievalMeter, "prism.rag.retrieval.cache.lookups", InstrumentKind.Counter, "{lookup}", "Lookups of the query vectors' cache, by outcome: hit, shared (the second level) or miss.", ["outcome"]),
        new(RetrievalMeter, "prism.rag.retrieval.corrections", InstrumentKind.Counter, "{round}", "Correction rounds of the corrective strategy: a rewritten query searched again.", [], Conditional: true),
        new(RetrievalMeter, "prism.rag.retrieval.grades", InstrumentKind.Counter, "{passage}", "Passages the corrective strategy graded, by grade.", ["grade"], Conditional: true),
        new(RetrievalMeter, "prism.rag.answers.unsupported", InstrumentKind.Counter, "{sentence}", "Sentences the answer check removed as unsupported by the passages.", [], Conditional: true),
        new(HostMeter, "prism.rag.host.memory.used", InstrumentKind.Gauge, "By", "The host process's working set.", []),
        new(HostMeter, "prism.rag.host.memory.limit", InstrumentKind.Gauge, "By", "The memory the process may use: the container's limit, or the machine's memory.", []),
        new(HostMeter, "prism.rag.host.disk.available", InstrumentKind.Gauge, "By", "The free space of the disk the host writes its temporary files to.", ["path"]),
        new(HostMeter, "prism.rag.host.disk.capacity", InstrumentKind.Gauge, "By", "The size of the disk the host writes its temporary files to.", ["path"]),
        new(SecretsMeter, "prism.rag.secrets.reveals", InstrumentKind.Counter, "{reveal}", "Secrets the Data Protection store revealed.", [], Conditional: true),
    ];

    /// <summary>The meters of <see cref="Instruments"/>.</summary>
    public static IReadOnlyList<string> Meters { get; } = [.. Instruments.Select(instrument => instrument.Meter).Distinct(StringComparer.Ordinal)];
}
