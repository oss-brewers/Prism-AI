using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>A source of tools (design 06, section 1; design 03, section 3): a tool package, the tools of an MCP server, or the built-in tools.
/// It describes its tools without creating them, so that an agent that uses them can be validated and hashed when it is built; and it creates
/// the functions for a run when the run first calls one of them. This is Prism-RAG's <c>IAgentToolProvider</c>, renamed. The functions are
/// invoked by the tool pipeline alone, which binds each call's <see cref="ToolContext"/>.</summary>
public interface IToolProvider
{
    /// <summary>The provider's name, as an agent refers to it.</summary>
    string Name { get; }

    /// <summary>Describes the tools without creating them: each with its name, description, schema and risk class (TOOL-6).</summary>
    /// <returns>The descriptors.</returns>
    IReadOnlyList<ToolDescriptor> Describe();

    /// <summary>Creates the tools for a run. A function is matched to its descriptor by name; one that <see cref="Describe"/> did not list is
    /// never offered.</summary>
    /// <param name="context">Who the tools are created for.</param>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The functions.</returns>
    ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct);
}
