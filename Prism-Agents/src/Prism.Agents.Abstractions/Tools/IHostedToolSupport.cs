using Prism.Gateway;

namespace Prism.Agents.Tools;

/// <summary>Says whether a model's provider offers a kind of tool it runs itself (design 05, section 10; plan 07, WP-6.10), for the check when an
/// agent is built: a definition that enables a hosted tool on a model that does not offer it is refused with <c>model.capability_missing</c>.
/// Prism Gateway's model descriptor does not declare these kinds yet (STATUS.md, section 2), so a host that enables a hosted tool registers
/// one; with none registered, no model offers any, and an agent that enables one does not build.</summary>
public interface IHostedToolSupport
{
    /// <summary>Whether a model offers a kind of hosted tool.</summary>
    /// <param name="model">The model's descriptor, from Prism Gateway's catalogue.</param>
    /// <param name="kind">The kind.</param>
    /// <returns>Whether it does.</returns>
    bool Offers(ModelDescriptor model, HostedToolKind kind);
}
