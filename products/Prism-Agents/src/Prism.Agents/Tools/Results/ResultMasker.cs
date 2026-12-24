using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using SecretMasker = Prism.Gateway.Hosting.SecretMasker;

namespace Prism.Agents.Tools.Results;

/// <summary>Masks a tool's result before it enters the history a model is sent (design 06, section 5; SEC-3, SEC-8). Every credential value
/// that was revealed in the process is masked, as Prism-RAG's result policy did: Prism Gateway's <see cref="SecretMasker"/> holds each value
/// that <c>Reveal</c> returned. Where the deployment sets <c>Prism:Agents:Redaction:MaskToolResults</c>, the result also passes the host's
/// redactor for the purpose <c>ModelCall</c>; a redactor that fails refuses the result with <c>redaction.failed</c> (SEC-9).</summary>
/// <param name="redactor">The host's redactor; none when null.</param>
/// <param name="redact">Whether results pass the redactor.</param>
internal sealed class ResultMasker(IRedactor? redactor, bool redact)
{
    /// <summary>The masker of a container.</summary>
    /// <param name="services">The host's services.</param>
    /// <returns>The masker.</returns>
    public static ResultMasker Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new(services.GetService<IRedactor>(), services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Redaction?.MaskToolResults == true);
    }

    /// <summary>Masks a result's text.</summary>
    /// <param name="tenant">The run's tenant, which the redactor is told.</param>
    /// <param name="text">The text.</param>
    /// <returns>The masked text.</returns>
    /// <exception cref="AgentException"><c>redaction.failed</c>: the redactor failed.</exception>
    public string Mask(TenantId tenant, string text)
    {
        var masked = SecretMasker.Mask(text);
        return redact ? RedactionPoints.ForModelCall(redactor, tenant, masked) : masked;
    }
}
