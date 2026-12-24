using System.Collections.Concurrent;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Definition;

/// <summary>A definition source over a dictionary, as a database of agents would be: versions by name, and a current one that can change.</summary>
internal sealed class DictionarySource : IAgentDefinitionSource
{
    private readonly ConcurrentDictionary<(string Name, string Version), AgentDefinition> _versions = new();
    private readonly ConcurrentDictionary<string, string> _current = new(StringComparer.Ordinal);

    public int Calls { get; private set; }

    public DictionarySource Add(AgentDefinition definition, bool current = true)
    {
        var version = definition.Version ?? throw new ArgumentException("A source's definitions name their versions.", nameof(definition));
        _versions[(definition.Name, version)] = definition;
        if (current)
        {
            _current[definition.Name] = version;
        }

        return this;
    }

    public void Remove(string name, string version) => _versions.TryRemove((name, version), out _);

    public ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        Calls++;
        var wanted = version ?? _current.GetValueOrDefault(name);
        return ValueTask.FromResult(wanted is not null && _versions.TryGetValue((name, wanted), out var definition) ? definition : null);
    }
}
