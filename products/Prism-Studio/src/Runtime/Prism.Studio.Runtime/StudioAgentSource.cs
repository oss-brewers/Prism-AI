using Prism.Agents;
using Prism.Agents.Tenancy;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Runtime;

/// <summary>Supplies Prism-Agents with agents that exist as published artefacts (L05, section 3): null for a tenant that is not a workspace,
/// for a missing version unless the name is pinned, for an unknown artefact and for a schema this runtime cannot build; the store's failure is
/// let through, which Prism-Agents treats as "try later".</summary>
public sealed class StudioAgentSource(IPublishedArtifactReader artefacts, AgentPlanBuilders builders, BuiltDefinitionCache cache) : IAgentDefinitionSource
{
    /// <inheritdoc />
    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        if (!WorkspaceId.TryParse(tenant.Value, out var workspace) || !ArtefactNames.IsValidName(name))
        {
            return null;
        }

        var artefact = version is null
            ? ArtefactNames.IsPinned(name) ? await artefacts.FindOnlyVersionAsync(workspace, name, ct) : null
            : await artefacts.FindAsync(workspace, new ArtefactRef(ArtefactKind.Agent, name, version), ct);
        if (artefact is null || builders.For(artefact.Schema) is not { } builder)
        {
            return null;
        }

        return await cache.GetOrBuildAsync(artefact, () => builder.BuildAsync(artefact, ct));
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
