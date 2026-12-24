using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>Registers the built-in tools of <c>PrismAI.Agents.Tools</c> with a host (design 06, section 10; plan 03, WP-2.9).</summary>
public static class BuiltInToolsBuilderExtensions
{
    /// <summary>Makes the built-in tools chosen available to the host's agents, one at a time: <c>AddBuiltInTools(t =&gt; t.AddFileTools())</c>.
    /// No built-in tool is on by default, and this gives none to an agent: an agent takes one by naming it, in configuration or with
    /// <c>AddTools(provider, "file_read")</c> where the provider is the host's <see cref="BuiltInToolProvider"/>. Called again, it adds to the
    /// same provider.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="configure">Chooses the tools.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddBuiltInTools(this PrismAgentsBuilder builder, Action<BuiltInToolsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var registration = builder.Services.FirstOrDefault(d => d.ServiceType == typeof(BuiltInToolsBuilder))?.ImplementationInstance as BuiltInToolsBuilder;
        if (registration is null)
        {
            registration = new BuiltInToolsBuilder();
            builder.Services.AddSingleton(registration);
            builder.Services.TryAddSingleton(sp => sp.GetRequiredService<BuiltInToolsBuilder>().Build());
            builder.Services.AddSingleton<IToolProvider>(sp => sp.GetRequiredService<BuiltInToolProvider>());
        }

        configure(registration);
        return builder;
    }
}
