using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Prism.Studio.Telemetry;

/// <summary>Studio's telemetry names (L11, section 5; design 09, section 4): the service, its activity sources, its meter and the attributes every
/// span and log scope of Studio's carries. <c>deploy/telemetry.json</c> is the committed list, and <c>TelemetryNamesTests</c> holds the two
/// together. Content — a prompt, an answer, a document, a tool's arguments, a secret — is never an attribute.</summary>
public static class StudioTelemetry
{
    /// <summary>The service's name.</summary>
    public const string ServiceName = "prism-studio";

    /// <summary>The service's namespace.</summary>
    public const string ServiceNamespace = "prism";

    /// <summary>The workspace, as the suite's tenant.</summary>
    public const string TenantAttribute = "prism.tenant.id";

    /// <summary>The run.</summary>
    public const string RunAttribute = "prism.run.id";

    /// <summary>The session.</summary>
    public const string SessionAttribute = "prism.session.id";

    /// <summary>The app.</summary>
    public const string AppAttribute = "prism.studio.app";

    /// <summary>The design.</summary>
    public const string DesignAttribute = "prism.studio.design";

    /// <summary>The design's version.</summary>
    public const string VersionAttribute = "prism.studio.version";

    /// <summary>The trace, in a log scope.</summary>
    public const string TraceAttribute = "trace.id";

    /// <summary>Designing: validation.</summary>
    public static readonly ActivitySource Design = new("Prism.Studio.Design");

    /// <summary>Publishing.</summary>
    public static readonly ActivitySource Publishing = new("Prism.Studio.Publishing");

    /// <summary>Apps and their runs.</summary>
    public static readonly ActivitySource Apps = new("Prism.Studio.Apps");

    /// <summary>The runtime pack: definitions built from artefacts, and nodes executed.</summary>
    public static readonly ActivitySource Runtime = new("Prism.Studio.Runtime");

    /// <summary>Calls through the planes, and the projection of settings into the components.</summary>
    public static readonly ActivitySource Planes = new("Prism.Studio.Planes");

    /// <summary>Studio's meter.</summary>
    public static readonly Meter Meter = new("Prism.Studio");

    /// <summary>Every activity source's name, for a tracer's registration.</summary>
    public static IReadOnlyList<string> SourceNames { get; } = [Design.Name, Publishing.Name, Apps.Name, Runtime.Name, Planes.Name];

    private static readonly AsyncLocal<Ambient?> _ambient = new();
    private static Func<string?> _tenantSource = static () => null;

    private sealed record Ambient(string? Tenant, string? Run, Ambient? Parent);

    /// <summary>Where the ambient tenant comes from when no telemetry scope names one: the host sets it to the workspace scope (L02, section 2), so
    /// that a span started in a workspace's work carries it without each caller passing it.</summary>
    public static void UseTenantSource(Func<string?> source) => _tenantSource = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>The ambient tenant: the innermost telemetry scope's, else the tenant source's.</summary>
    public static string? CurrentTenant => Find(static a => a.Tenant) ?? _tenantSource();

    /// <summary>The ambient run, when the work belongs to one.</summary>
    public static string? CurrentRun => Find(static a => a.Run);

    /// <summary>Opens a telemetry scope of a tenant and, optionally, a run: spans started inside carry them. Dispose it to close it.</summary>
    public static IDisposable Begin(string? tenant, string? run = null)
    {
        var parent = _ambient.Value;
        _ambient.Value = new Ambient(tenant, run, parent);
        return new Closer(parent);
    }

    /// <summary>Starts a span of Studio's with the ambient tenant and run, or its parent's; null when nothing listens.</summary>
    public static Activity? Start(ActivitySource source, string name, ActivityKind kind = ActivityKind.Internal)
    {
        ArgumentNullException.ThrowIfNull(source);
        // A span of Studio's inside another carries its parent's tenant and run when no scope names them: a plane call inside a request, a
        // projection or a run.
        var parent = Activity.Current;
        var activity = source.StartActivity(name, kind);
        if (activity is null)
        {
            return null;
        }

        if ((CurrentTenant ?? parent?.GetTagItem(TenantAttribute) as string) is { } tenant)
        {
            activity.SetTag(TenantAttribute, tenant);
        }

        if ((CurrentRun ?? parent?.GetTagItem(RunAttribute) as string) is { } run)
        {
            activity.SetTag(RunAttribute, run);
        }

        return activity;
    }

    /// <summary>The state of a log scope: the tenant, the run where there is one, and the trace.</summary>
    public static IReadOnlyList<KeyValuePair<string, object?>> LogScope(string tenant, string? run = null)
    {
        var state = new List<KeyValuePair<string, object?>>(3) { new(TenantAttribute, tenant) };
        if (run is not null)
        {
            state.Add(new(RunAttribute, run));
        }

        if (Activity.Current is { } activity)
        {
            state.Add(new(TraceAttribute, activity.TraceId.ToString()));
        }

        return state;
    }

    /// <summary>Marks a span failed with the error's code, never its message (which may quote content).</summary>
    public static void Fail(this Activity? activity, string code)
    {
        activity?.SetStatus(ActivityStatusCode.Error, code);
        activity?.SetTag("error.type", code);
    }

    private static string? Find(Func<Ambient, string?> pick)
    {
        for (var frame = _ambient.Value; frame is not null; frame = frame.Parent)
        {
            if (pick(frame) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private sealed class Closer(Ambient? parent) : IDisposable
    {
        private bool _closed;

        public void Dispose()
        {
            if (!_closed)
            {
                _ambient.Value = parent;
                _closed = true;
            }
        }
    }
}
