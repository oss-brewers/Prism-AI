using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The one place where a tool's function is invoked (design 06, section 2; plan 03, exit criterion 1): an architecture rule holds every
/// other type of the source projects away from <see cref="AIFunction.InvokeAsync"/>. A call reaches it only after screening allowed it and
/// the journal marked it started where it can change state. It binds the call's <see cref="ToolContext"/> into the arguments' context, where
/// a <see cref="ToolContext"/> parameter is filled from (design 04, section 5.7), so that no static or async-local is needed, and resolves a
/// provider's tool to the function the provider creates for the run.</summary>
/// <remarks>Timeouts, retries and the result limits join here with WP-2.3 and WP-2.4.</remarks>
internal static class ToolCallPipeline
{
    /// <summary>Invokes a tool's function for an allowed call.</summary>
    /// <param name="function">The function the agent's definition holds for the tool.</param>
    /// <param name="arguments">The arguments the call runs with.</param>
    /// <param name="context">The call's context.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>What the function returned.</returns>
    public static async ValueTask<object?> InvokeAsync(AIFunction function, AIFunctionArguments arguments, ToolContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        var target = function is ProvidedToolFunction provided ? await ResolveAsync(provided, context, ct) : function;
        return await target.InvokeAsync(Bind(arguments, context), ct);
    }

    /// <summary>The arguments of a call with its context bound: the model's values, and the context under <c>typeof(ToolContext)</c>. A value
    /// of the model's can never stand in for the context, which is not an argument.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="context">The context.</param>
    /// <returns>A copy of the arguments, with the context.</returns>
    public static AIFunctionArguments Bind(AIFunctionArguments arguments, ToolContext context)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        var bag = arguments.Context is { } existing ? new Dictionary<object, object?>(existing) : [];
        bag[typeof(ToolContext)] = context;
        return new AIFunctionArguments(arguments, StringComparer.Ordinal) { Services = arguments.Services ?? context.Services, Context = bag };
    }

    // A provider creates its functions for a run (design 06, section 1); one it did not create for the tool is a failure of the call.
    private static async ValueTask<AIFunction> ResolveAsync(ProvidedToolFunction provided, ToolContext context, CancellationToken ct)
    {
        var created = await provided.Provider.CreateToolsAsync(new ToolActivationContext(context.Tenant, context.Run, context.Agent, context.User, context.Services), ct);
        return ToolRegistry.Match(created ?? [], provided.Name) is { } function && function is not ProvidedToolFunction
            ? function
            : throw new InvalidOperationException($"The tool provider '{provided.Provider.Name}' did not create the tool '{provided.Name}' that it describes.");
    }
}
