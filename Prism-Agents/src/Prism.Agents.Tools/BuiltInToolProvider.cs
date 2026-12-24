using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>The provider of the built-in tools a host or a definition chose (design 06, sections 1 and 10): it describes them, each with its
/// risk class and schema, and creates them for a run. Its functions are invoked by the tool pipeline alone, which screens each call and binds
/// its <see cref="ToolContext"/>; a function called outside the pipeline refuses to run.</summary>
public sealed class BuiltInToolProvider : IToolProvider
{
    private readonly IReadOnlyList<AIFunction> _functions;
    private readonly IReadOnlyList<ToolDescriptor> _descriptors;

    internal BuiltInToolProvider(IReadOnlyList<BuiltInFunction> functions)
    {
        _functions = [.. functions];
        _descriptors = [.. functions.Select(f => f.Descriptor)];
    }

    /// <inheritdoc />
    public string Name => BuiltInTools.ProviderName;

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => _descriptors;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_functions);
    }
}
