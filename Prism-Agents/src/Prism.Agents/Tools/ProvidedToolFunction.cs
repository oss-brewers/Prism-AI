using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>The function of a provider's tool in an agent's definition (design 06, section 1): the descriptor's name, description and schema,
/// which the model is offered and the configuration hash reads, and the provider that creates the real function for a run. It is never invoked
/// itself: the tool pipeline resolves the provider's function for the run and invokes that.</summary>
internal sealed class ProvidedToolFunction(IToolProvider provider, ToolDescriptor descriptor) : AIFunction
{
    public IToolProvider Provider { get; } = provider;

    public ToolDescriptor Descriptor { get; } = descriptor;

    public override string Name => Descriptor.Name;

    public override string Description => Descriptor.Description;

    public override JsonElement JsonSchema => Descriptor.ParameterSchema;

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
        throw new InvalidOperationException($"The tool '{Name}' of the provider '{Provider.Name}' is created for a run and invoked by the tool pipeline.");
}
