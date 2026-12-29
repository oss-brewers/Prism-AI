using System.Diagnostics.Metrics;

namespace Prism.Studio.Telemetry;

/// <summary>Studio's instruments (design 09, section 4), on <see cref="StudioTelemetry.Meter"/>. Every one is created here, whether or not its
/// producer exists yet, so that what the host registers is the committed list. No attribute names a workspace: a metric's attributes are
/// bounded, and a workspace's view filters by the spans and logs, which carry the tenant.</summary>
public static class StudioInstruments
{
    /// <summary>An attribute: an app's kind.</summary>
    public const string AppKindAttribute = "prism.studio.app.kind";

    /// <summary>An attribute: <c>ok</c>, <c>refused</c> or <c>failed</c>, or an error's code.</summary>
    public const string OutcomeAttribute = "outcome";

    /// <summary>An attribute: the plane.</summary>
    public const string PlaneAttribute = "prism.studio.plane";

    /// <summary>An attribute: the plane's operation.</summary>
    public const string OperationAttribute = "prism.studio.operation";

    /// <summary>An attribute: a design's kind, or an inbox item's.</summary>
    public const string KindAttribute = "prism.studio.kind";

    /// <summary>An attribute: a finding's code.</summary>
    public const string CodeAttribute = "prism.studio.code";

    /// <summary>An attribute: which reader read an artefact.</summary>
    public const string ReaderAttribute = "prism.studio.reader";

    /// <summary>An attribute: whether the read was served from the cache.</summary>
    public const string CacheHitAttribute = "prism.studio.cache_hit";

    /// <summary>The outcome of a call that succeeded.</summary>
    public const string Ok = "ok";

    /// <summary>Requests by app kind and outcome.</summary>
    public static readonly Counter<long> AppRequests = StudioTelemetry.Meter.CreateCounter<long>("prism.studio.app.requests", "{request}", "Requests to apps, by app kind and outcome");

    /// <summary>From a request to the first event sent.</summary>
    public static readonly Histogram<double> AppFirstEvent = StudioTelemetry.Meter.CreateHistogram<double>("prism.studio.app.first_event.duration", "s", "From a request to an app to the first event sent");

    /// <summary>Studio's own time before the component is called (STU-PERF-4).</summary>
    public static readonly Histogram<double> AppOverhead = StudioTelemetry.Meter.CreateHistogram<double>("prism.studio.app.overhead.duration", "s", "Studio's own time before the component is called");

    /// <summary>Open event streams.</summary>
    public static readonly UpDownCounter<long> StreamsOpen = StudioTelemetry.Meter.CreateUpDownCounter<long>("prism.studio.streams.open", "{stream}", "Open event streams");

    /// <summary>Publications by kind and outcome.</summary>
    public static readonly Counter<long> Publications = StudioTelemetry.Meter.CreateCounter<long>("prism.studio.publications", "{publication}", "Publications, by design kind and outcome");

    /// <summary>A publication's duration.</summary>
    public static readonly Histogram<double> PublicationDuration = StudioTelemetry.Meter.CreateHistogram<double>("prism.studio.publication.duration", "s", "A publication's duration");

    /// <summary>Validation findings by code.</summary>
    public static readonly Counter<long> ValidationFindings = StudioTelemetry.Meter.CreateCounter<long>("prism.studio.validation.findings", "{finding}", "Validation findings, by code");

    /// <summary>Artefact reads by reader and cache hit.</summary>
    public static readonly Counter<long> ArtefactReads = StudioTelemetry.Meter.CreateCounter<long>("prism.studio.artefact.reads", "{read}", "Artefact reads, by reader and cache hit");

    /// <summary>Items waiting in the inbox, by kind.</summary>
    public static readonly Gauge<long> InboxWaiting = StudioTelemetry.Meter.CreateGauge<long>("prism.studio.inbox.waiting", "{item}", "Items waiting in the inbox, by kind");

    /// <summary>From an item's arrival to its decision.</summary>
    public static readonly Histogram<double> InboxWait = StudioTelemetry.Meter.CreateHistogram<double>("prism.studio.inbox.wait.duration", "s", "From an inbox item's arrival to its decision");

    /// <summary>The age of the oldest due schedule.</summary>
    public static readonly Gauge<double> SchedulerLag = StudioTelemetry.Meter.CreateGauge<double>("prism.studio.scheduler.lag", "s", "The age of the oldest due schedule");

    /// <summary>Projections not yet applied.</summary>
    public static readonly Gauge<long> ProvisioningPending = StudioTelemetry.Meter.CreateGauge<long>("prism.studio.provisioning.pending", "{projection}", "Projections of settings not yet applied");

    /// <summary>Calls through the planes, by plane, operation and outcome.</summary>
    public static readonly Counter<long> PlaneCalls = StudioTelemetry.Meter.CreateCounter<long>("prism.studio.plane.calls", "{call}", "Calls through the planes, by plane, operation and outcome");
}
