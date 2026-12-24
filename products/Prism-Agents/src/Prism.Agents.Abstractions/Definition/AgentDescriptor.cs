namespace Prism.Agents;

/// <summary>A definition as the catalogue holds it: the definition, its version and the hash of its configuration (design 04, section 2.2).</summary>
/// <param name="Definition">The definition.</param>
/// <param name="Version">The version: the definition's own, or the one derived from the hash.</param>
/// <param name="ConfigHash">The SHA-256 of the canonical form of the definition, in lower-case hexadecimal.</param>
public sealed record AgentDescriptor(AgentDefinition Definition, string Version, string ConfigHash)
{
    /// <summary>The agent's name.</summary>
    public string Name => Definition.Name;
}
