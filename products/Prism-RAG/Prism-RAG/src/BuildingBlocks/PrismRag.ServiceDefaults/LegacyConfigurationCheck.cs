using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrismRag.ServiceDefaults;

/// <summary>
/// Warns, once at start-up, about settings under the old root <c>PrismRag:</c>. The configuration root is
/// <c>Prism:Rag:</c> (work package C0.7 of the context layer's plan); the old root is not read, since nothing was released
/// under it, so a key there has no effect and is most likely a deployment asset that was not renamed.
/// </summary>
/// <param name="configuration">The host's configuration.</param>
/// <param name="logger">Where the warning goes.</param>
public sealed partial class LegacyConfigurationCheck(IConfiguration configuration, ILogger<LegacyConfigurationCheck> logger) : IHostedService
{
    /// <summary>The root that is no longer read.</summary>
    public const string LegacyRoot = "PrismRag";

    /// <summary>The keys found under the old root, in order.</summary>
    /// <param name="configuration">The configuration to look in.</param>
    public static IReadOnlyList<string> LegacyKeys(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return [.. configuration.GetSection(LegacyRoot).AsEnumerable(makePathsRelative: false)
            .Where(pair => pair.Value is not null)
            .Select(pair => pair.Key)
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var keys = LegacyKeys(configuration);
        if (keys.Count > 0)
        {
            LogLegacyKeys(logger, keys.Count, string.Join(", ", keys));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} setting(s) under the old root PrismRag: are ignored; the root is now Prism:Rag: (environment variables Prism__Rag__…): {Keys}")]
    private static partial void LogLegacyKeys(ILogger logger, int count, string keys);
}
