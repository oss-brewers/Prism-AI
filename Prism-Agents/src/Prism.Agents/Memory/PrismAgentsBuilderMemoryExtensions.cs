using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Memory;

namespace Prism.Agents;

/// <summary>Registers long-term memory and what erases a user's data (design 07, section 5; MEM-4, MEM-6). The core ships the contract and the
/// registration, and no store: a memory provider comes from the Prism-RAG connection or from the host (MEM-5).</summary>
public static class PrismAgentsBuilderMemoryExtensions
{
    /// <summary>Registers a memory provider for the agents that add it with <c>AddMemory</c>: it is registered as an <see cref="IUserDataEraser"/>,
    /// so that deleting a user or a tenant reaches what it stored, and as itself, for an agent written in configuration to name.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="provider">The memory provider.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddMemoryProvider(this PrismAgentsBuilder builder, MemoryContextProvider provider)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(provider);
        builder.Services.AddSingleton(provider);
        return builder.AddUserDataEraser(provider);
    }

    /// <summary>Registers something that holds data of users, so that deleting a user or a tenant reaches it (MEM-6, TEN-8). A provider
    /// registered twice is registered once.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="eraser">The eraser.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddUserDataEraser(this PrismAgentsBuilder builder, IUserDataEraser eraser)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(eraser);
        if (!builder.Services.Any(d => d.ServiceType == typeof(IUserDataEraser) && ReferenceEquals(d.ImplementationInstance, eraser)))
        {
            builder.Services.AddSingleton(eraser);
        }

        return builder;
    }
}
