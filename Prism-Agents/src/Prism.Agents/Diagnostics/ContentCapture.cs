using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Diagnostics;

/// <summary>Whether content may reach a run's spans (design 11, section 5; OBS-4, SEC-8): only when the deployment's
/// <c>Prism:Agents:Telemetry:CaptureContent</c> is on <b>and</b> the tenant's settings allow it, and then only after the registered redactor,
/// with the purpose <c>Telemetry</c>; content the redactor fails on is withheld. Without both, spans carry sizes, counts and identifiers. Logs
/// never carry content, whatever this says. The framework's own instrumentation is set from the same policy, so that an environment variable
/// cannot override a tenant: its <c>EnableSensitiveData</c> is on only when content is captured and no redactor is registered, since the
/// framework puts content on its spans without passing a redactor.</summary>
internal sealed class ContentCapture
{
    private ContentCapture(bool enabled, IRedactor? redactor, TenantId tenant)
    {
        Enabled = enabled;
        Redactor = redactor;
        Tenant = tenant;
    }

    /// <summary>No content is captured.</summary>
    public static ContentCapture Off { get; } = new(false, null, default);

    /// <summary>Whether content is captured.</summary>
    public bool Enabled { get; }

    /// <summary>The redactor content passes first; none when none is registered.</summary>
    public IRedactor? Redactor { get; }

    /// <summary>The tenant whose content it is.</summary>
    public TenantId Tenant { get; }

    /// <summary>What the framework's <c>EnableSensitiveData</c> is set to: on only when content is captured and nothing would have to be
    /// redacted first.</summary>
    public bool FrameworkSensitiveData => Enabled && Redactor is null;

    /// <summary>The policy for a run: off unless the deployment and the tenant both allow it. The tenant's settings in effect are read only when
    /// the deployment captures content; a store that cannot be read leaves capture off.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The policy.</returns>
    public static async ValueTask<ContentCapture> ForAsync(IServiceProvider? services, RunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (services?.GetService<IOptions<PrismAgentsOptions>>()?.Value.Telemetry is not { CaptureContent: true })
        {
            return Off;
        }

        try
        {
            var settings = await PolicyServices.Of(services).Settings.GetAsync(run.Tenant, run.SettingsVersion, ct);
            return settings.Settings.CaptureContent ? new ContentCapture(true, services.GetService<IRedactor>(), run.Tenant) : Off;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Off;
        }
    }

    /// <summary>Puts content on a span, redacted first, when content is captured and the span records data; otherwise nothing.</summary>
    /// <param name="activity">The span.</param>
    /// <param name="key">The attribute.</param>
    /// <param name="text">The content.</param>
    public void Put(Activity? activity, string key, string? text)
    {
        if (!Enabled || activity is not { IsAllDataRequested: true } || text is null)
        {
            return;
        }

        activity.SetTag(key, RedactionPoints.ForTelemetry(Redactor, Tenant, text));
    }
}
