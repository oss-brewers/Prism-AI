using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>Makes a tool's function from a .NET method (design 06, section 1; TOOL-1, TOOL-7): the name, the description and the schema come
/// from the method's signature and its <c>Description</c> attributes, as <see cref="AIFunctionFactory"/> derives them; a parameter of type
/// <see cref="ToolContext"/> is bound by the tool pipeline from the call's <see cref="AIFunctionArguments.Context"/> and left out of the schema,
/// so the model neither sees nor supplies it. <c>AgentBuilder.AddTool</c> uses it for a delegate; a tool package uses it for its own
/// functions.</summary>
public static class ToolFunctions
{
    private const string Reflects = "A tool made from a delegate reflects over the delegate's method; pass an AIFunction made with a JsonSerializerOptions of a source-generated context instead.";

    /// <summary>Makes the function of a method.</summary>
    /// <param name="method">The method.</param>
    /// <param name="name">The tool's name; the method's when null.</param>
    /// <param name="description">What the model is told the tool does; the method's <c>Description</c> attribute when null.</param>
    /// <returns>The function.</returns>
    [RequiresUnreferencedCode(Reflects)]
    [RequiresDynamicCode(Reflects)]
    public static AIFunction Create(Delegate method, string? name = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(method);
        return AIFunctionFactory.Create(method, Options(name, description));
    }

    /// <summary>The options of <see cref="AIFunctionFactory"/> that bind a <see cref="ToolContext"/> parameter, for a function made in another
    /// way, such as from a method of an instance.</summary>
    /// <param name="name">The tool's name; the method's when null.</param>
    /// <param name="description">What the model is told the tool does.</param>
    /// <returns>The options.</returns>
    public static AIFunctionFactoryOptions Options(string? name = null, string? description = null) => new()
    {
        Name = name,
        Description = description,
        ConfigureParameterBinding = Bind,
    };

    private static AIFunctionFactoryOptions.ParameterBindingOptions Bind(ParameterInfo parameter) =>
        parameter.ParameterType == typeof(ToolContext)
            ? new AIFunctionFactoryOptions.ParameterBindingOptions { ExcludeFromSchema = true, BindParameter = static (p, arguments) => Context(p, arguments) }
            : default;

    // The pipeline places the context in the call's arguments; a call that has none was not made through the pipeline, and is refused.
    private static ToolContext Context(ParameterInfo parameter, AIFunctionArguments arguments) =>
        ToolContext.From(arguments) ?? throw new InvalidOperationException(
            $"The parameter '{parameter.Name}' of type ToolContext is bound by the tool pipeline, and this call was not made through it.");
}
