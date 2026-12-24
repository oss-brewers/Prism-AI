using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Prism.Agents.Sandbox.Remote;

/// <summary>The remote provider's settings, under <c>Prism:Agents:Sandbox:Remote</c> (design 10, section 8.3). The executor's address is the
/// operator's configuration, never a tenant's; the limits of each execution come with each acquisition, from the deployment's, the tenant's and
/// the agent's policy (<c>Prism:Agents:Sandbox</c>).</summary>
public sealed class RemoteSandboxOptions
{
    /// <summary>The configuration section: <c>Prism:Agents:Sandbox:Remote</c>.</summary>
    public const string SectionName = "Prism:Agents:Sandbox:Remote";

    /// <summary>The executor's base address, such as <c>https://executor.internal:8443/</c>. Its connections pass the outbound guard
    /// (<c>Prism:Agents:Http:Outbound</c>), under the purpose <c>sandbox:remote</c>: an executor on a private address is listed in the guard's
    /// <c>AllowedHostsByPurpose:sandbox</c>, not in its <c>AllowedHosts</c>, which every purpose shares (WP-9.4, finding R-18). An <c>http</c>
    /// address needs <see cref="AllowPlainHttp"/>.</summary>
    public Uri? Url { get; set; }

    /// <summary>Lets the provider reach the executor over plain <c>http</c>, to the host of <see cref="Url"/> alone, while every other client of the
    /// outbound guard still needs TLS (design 09, section 11; NFR-SEC-1: a plain-text connection needs a setting on that connection). The host's
    /// start-up log names the connection. Required for an <c>http</c> address. Default: false.</summary>
    public bool AllowPlainHttp { get; set; }

    /// <summary>The name of the deployment's secret that holds the executor's bearer token, read through the host's secret provider; no token is
    /// sent when null, which only an executor in development accepts.</summary>
    public string? TokenSecret { get; set; }

    /// <summary>Lets the provider talk protocol 1.0 to an executor that does not speak 1.1, such as Prism-RAG's executor of today. Such an
    /// executor applies the time and memory limits alone and reports no isolation level, so it serves only a minimum of shared kernel, and its
    /// executions are audited as without the other limits and the image (design 10, section 8.3). Default: false.</summary>
    public bool AllowProtocol10 { get; set; }

    /// <summary>The highest isolation level this executor is trusted to give: the level an executor reports is a claim, and a claim above this
    /// is reported at this level, with a warning (SBX-3). Default: <see cref="SandboxIsolation.SharedKernel"/>, so that an operator lists an
    /// executor for a higher level on purpose.</summary>
    public SandboxIsolation TrustedIsolation { get; set; } = SandboxIsolation.SharedKernel;

    /// <summary>The languages the executor runs, as the provider declares them before it has asked the executor, and those of an executor of
    /// protocol 1.0, which does not say. Default: <c>python</c> and <c>javascript</c>.</summary>
    public IList<string> Languages { get; set; } = ["python", "javascript"];

    /// <summary>How long beyond an execution's wall-clock limit the provider waits for its answer before it gives up, without sending it again.
    /// Positive, at most 10 minutes. Default: 30 seconds.</summary>
    public TimeSpan ExecutionMargin { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long what the executor said of itself is kept before it is asked again. Positive. Default: 5 minutes.</summary>
    public TimeSpan CapabilitiesLifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Reads <see cref="SectionName"/> of a configuration over these settings; a key that is absent leaves its setting as it is.</summary>
    /// <param name="configuration">The configuration.</param>
    public void Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        Url = section[nameof(Url)] is { Length: > 0 } url ? new Uri(url, UriKind.Absolute) : Url;
        TokenSecret = section[nameof(TokenSecret)] ?? TokenSecret;
        AllowPlainHttp = section[nameof(AllowPlainHttp)] is { Length: > 0 } plain ? bool.Parse(plain) : AllowPlainHttp;
        AllowProtocol10 = section[nameof(AllowProtocol10)] is { Length: > 0 } allow ? bool.Parse(allow) : AllowProtocol10;
        TrustedIsolation = section[nameof(TrustedIsolation)] is { Length: > 0 } trusted ? Enum.Parse<SandboxIsolation>(trusted, ignoreCase: true) : TrustedIsolation;
        ExecutionMargin = Time(section[nameof(ExecutionMargin)]) ?? ExecutionMargin;
        CapabilitiesLifetime = Time(section[nameof(CapabilitiesLifetime)]) ?? CapabilitiesLifetime;
        var languages = section.GetSection(nameof(Languages)).GetChildren().Select(c => c.Value).OfType<string>().ToList();
        if (languages.Count > 0)
        {
            Languages = languages;
        }
    }

    private static TimeSpan? Time(string? text) => text is { Length: > 0 } ? TimeSpan.Parse(text, CultureInfo.InvariantCulture) : null;
}
