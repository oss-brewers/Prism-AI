using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Prism.Agents;

/// <summary>What <c>AddPrismAgents</c> returns: the host's services, to which adapters attach their registrations by extension methods on
/// this type (design 01, section 6; design 03, section 2). A registration made later replaces an earlier one for a single-valued
/// extension point; a default of the core is used only where the host registered nothing of its own.</summary>
public sealed class PrismAgentsBuilder
{
    /// <summary>Creates the builder over a service collection.</summary>
    /// <param name="services">The host's services.</param>
    public PrismAgentsBuilder(IServiceCollection services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Uses a clock of the host's own in place of <see cref="TimeProvider.System"/>: every timeout, expiry and limit reads it
    /// (design 01, section 5; EVL-5).</summary>
    /// <param name="time">The clock.</param>
    /// <returns>This builder.</returns>
    public PrismAgentsBuilder UseTimeProvider(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        Services.Replace(ServiceDescriptor.Singleton(time));
        return this;
    }
}
