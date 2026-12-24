using System.Collections.Frozen;
using Prism.Agents.Storage;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>Which origins may call which tools (design 06, section 11; design 10, section 12; SBX-9). The model may call every tool the allow-list
/// lets it; another origin only the tools the policy names for it. The default, <see cref="ModelOnly"/>, names none: in version 1.0 no sandbox
/// provider can call a host tool (ADR-024), and the entry for other origins exists so that no second path to a tool is ever written.</summary>
internal sealed class OriginPolicy
{
    private readonly FrozenDictionary<ToolCallOrigin, FrozenSet<string>> _allowed;

    private OriginPolicy(FrozenDictionary<ToolCallOrigin, FrozenSet<string>> allowed) => _allowed = allowed;

    /// <summary>The default: the model's calls alone.</summary>
    public static OriginPolicy ModelOnly { get; } = new(FrozenDictionary<ToolCallOrigin, FrozenSet<string>>.Empty);

    /// <summary>A policy that also lets an origin call the tools named.</summary>
    /// <param name="origin">The origin.</param>
    /// <param name="tools">The tools, by name.</param>
    /// <returns>The policy.</returns>
    public OriginPolicy Allow(ToolCallOrigin origin, params IEnumerable<string> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var allowed = _allowed.ToDictionary(p => p.Key, p => (IEnumerable<string>)p.Value);
        allowed[origin] = allowed.TryGetValue(origin, out var existing) ? existing.Concat(tools) : tools;
        return new(allowed.ToFrozenDictionary(p => p.Key, p => p.Value.ToFrozenSet(StringComparer.Ordinal)));
    }

    /// <summary>Whether a call of a tool from an origin may run, as far as its origin goes.</summary>
    /// <param name="origin">The origin.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>Whether it may.</returns>
    public bool Permits(ToolCallOrigin origin, string tool) =>
        origin == ToolCallOrigin.Model || (_allowed.TryGetValue(origin, out var tools) && tools.Contains(tool));
}
