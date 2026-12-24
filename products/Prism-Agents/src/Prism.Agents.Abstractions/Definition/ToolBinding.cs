using Microsoft.Extensions.AI;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>A tool of an agent: the framework's function, and the descriptor beside it (design 04, section 2; design 06, section 1). Two
/// bindings are equal when their descriptors are: the function is code, and code is not compared (design 04, section 2.1).</summary>
/// <param name="Function">The function the model calls.</param>
/// <param name="Descriptor">What Prism-Agents knows of it: the risk class above all.</param>
public sealed record ToolBinding(AIFunction Function, ToolDescriptor Descriptor)
{
    /// <summary>The tool's name.</summary>
    public string Name => Descriptor.Name;

    /// <inheritdoc />
    public bool Equals(ToolBinding? other) => other is not null && Descriptor.Equals(other.Descriptor);

    /// <inheritdoc />
    public override int GetHashCode() => Descriptor.GetHashCode();
}
