using Prism.Agents;
using Prism.Agents.Tenancy;
using Prism.Studio.Artefacts;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Runtime;

/// <summary>Supplies Prism-Agents with agents that exist as published artefacts (L05, section 3): null for a tenant that is not a workspace,
/// for a missing version unless the name is pinned, for an unknown artefact and for a schema this runtime cannot build; the store's failure is
/// let through, which Prism-Agents treats as "try later".</summary>
public sealed class StudioAgentSource(IPublishedArtifactReader artefacts, AgentPlanBuilders builders, BuiltDefinitionCache cache, ArtefactReadMonitor? monitor = null)
    : IAgentDefinitionSource
{
    /// <summary>The reader's name, as the instrument <c>prism.studio.artefact.reads</c> carries it.</summary>
    public const string Reader = "agents";

    /// <inheritdoc />
    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        if (!WorkspaceId.TryParse(tenant.Value, out var workspace) || !ArtefactNames.IsValidName(name))
        {
            return null;
        }

        // studio.runtime.build (L11, section 5): a child of the component's own span that asked for the definition.
        using var span = StudioTelemetry.Start(StudioTelemetry.Runtime, "studio.runtime.build");
        span?.SetTag(StudioTelemetry.TenantAttribute, workspace.Value);
        span?.SetTag("prism.studio.artefact.kind", "agent");
        span?.SetTag("prism.studio.artefact.name", name);
        span?.SetTag("prism.studio.artefact.version", version);
        PublishedArtefact? artefact;
        try
        {
            artefact = version is null
                ? ArtefactNames.IsPinned(name) ? await artefacts.FindOnlyVersionAsync(workspace, name, ct) : null
                : await artefacts.FindAsync(workspace, new ArtefactRef(ArtefactKind.Agent, name, version), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            monitor?.Record(Reader, ok: false);
            span.Fail(exception.GetType().Name);
            throw;
        }

        monitor?.Record(Reader, ok: true);
        if (artefact is null || builders.For(artefact.Schema) is not { } builder)
        {
            span?.SetTag("prism.studio.outcome", "not_found");
            return null;
        }

        var built = false;
        var definition = await cache.GetOrBuildAsync(artefact, () =>
        {
            built = true;
            return builder.BuildAsync(artefact, ct);
        });
        span?.SetTag(StudioInstruments.CacheHitAttribute, !built);
        StudioInstruments.ArtefactReads.Add(1, new(StudioInstruments.ReaderAttribute, Reader), new(StudioInstruments.CacheHitAttribute, !built));
        return definition;
    }
}

/// <summary>This host's last read of the artefact store and its outcome, for the health page (design 09, section 2.5).</summary>
public sealed class ArtefactReadMonitor(TimeProvider time)
{
    private readonly Lock _gate = new();
    private (string Reader, DateTimeOffset At, bool Ok)? _last;

    /// <summary>The last read: which reader, when, and whether the store answered.</summary>
    public (string Reader, DateTimeOffset At, bool Ok)? Last
    {
        get
        {
            lock (_gate)
            {
                return _last;
            }
        }
    }

    /// <summary>Records a read.</summary>
    public void Record(string reader, bool ok)
    {
        lock (_gate)
        {
            _last = (reader, time.GetUtcNow(), ok);
        }
    }
}

/// <summary>The definitions built from artefacts (L05, section 2): an artefact never changes, so its definition is built once; concurrent
/// lookups wait for one build; a failed build is not kept; a test artefact's definition leaves at its expiry; at most <see cref="Capacity"/>
/// definitions, the least recently used out first.</summary>
public sealed class BuiltDefinitionCache(TimeProvider time, int capacity = BuiltDefinitionCache.DefaultCapacity)
{
    /// <summary>The definitions kept by default.</summary>
    public const int DefaultCapacity = 2000;

    private readonly Dictionary<(WorkspaceId, ArtefactRef), LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _order = new();
    private readonly Lock _gate = new();

    private sealed record Entry((WorkspaceId, ArtefactRef) Key, Task<AgentDefinition> Build, DateTimeOffset? ExpiresAt);

    /// <summary>The definitions it can keep.</summary>
    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    /// <summary>The definitions it keeps.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>The definition of an artefact: the one built before, or the one this call builds.</summary>
    public async ValueTask<AgentDefinition> GetOrBuildAsync(PublishedArtefact artefact, Func<ValueTask<AgentDefinition>> build)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        ArgumentNullException.ThrowIfNull(build);
        var key = (artefact.Workspace, artefact.Ref);
        Entry entry;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node) && (node.Value.ExpiresAt is null || node.Value.ExpiresAt > time.GetUtcNow()))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                entry = node.Value;
            }
            else
            {
                if (node is not null)
                {
                    Remove(node);
                }

                entry = new Entry(key, build().AsTask(), artefact.ExpiresAt);
                _entries[key] = _order.AddFirst(entry);
                while (_entries.Count > Capacity)
                {
                    Remove(_order.Last!);
                }
            }
        }

        try
        {
            return await entry.Build;
        }
        catch
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var failed) && ReferenceEquals(failed.Value, entry))
                {
                    Remove(failed);
                }
            }

            throw;
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _order.Remove(node);
        _entries.Remove(node.Value.Key);
    }
}

/// <summary>The health page's artefact reader check (design 09, section 2.5): this runtime host's last read of the artefact store and its outcome.</summary>
public sealed class ArtefactReadHealth(ArtefactReadMonitor monitor) : Infrastructure.Health.ISystemHealthContributor, Infrastructure.Health.IDeploymentHealthContributor
{
    /// <summary>The check's name.</summary>
    public const string Name = "artefact-reader";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> ReadAsync(WorkspaceId workspace, CancellationToken ct) => Read();

    // The operator's health page reads the same check: it is this host's, whichever workspace asks.
    ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> Infrastructure.Health.IDeploymentHealthContributor.ReadAsync(CancellationToken ct) => Read();

    private ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> Read()
    {
        Infrastructure.Health.HealthCheckView view = monitor.Last switch
        {
            null => new(Name, Infrastructure.Health.HealthState.Healthy, "This runtime host has read no artefact since it started."),
            { Ok: true } last => new(Name, Infrastructure.Health.HealthState.Healthy, "This runtime host's last read of the published artefacts succeeded.") { At = last.At },
            { } last => new(Name, Infrastructure.Health.HealthState.Degraded, "This runtime host's last read of the published artefacts failed; runs wait and try again.") { At = last.At },
        };
        return ValueTask.FromResult<IReadOnlyList<Infrastructure.Health.HealthCheckView>>([view]);
    }
}
