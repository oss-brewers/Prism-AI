using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Cache.Redis;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(CacheRedisPlugin))]

namespace PrismRag.Plugins.Cache.Redis;

/// <summary>The distributed cache and the lease provider on Redis or Valkey, under the provider key <c>redis</c> for both ports.</summary>
public sealed class CacheRedisPlugin() : PrismRagPluginBase(PluginId, "Redis cache and leases", PortId.Cache, PortId.Leases)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "cache.redis";

    /// <summary>The provider key of both ports, as it is set in <c>Prism:Rag:Plugins:Cache:Provider</c> and <c>Prism:Rag:Plugins:Leases:Provider</c>.</summary>
    public const string ProviderKey = "redis";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(RedisOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<RedisConnection>();
        builder
            .AddProvider<IDistributedCache, RedisDistributedCache>(PortId.Cache, ProviderKey)
            .AddLeaseProvider<RedisLeaseProvider>(ProviderKey)
            .AddHealthCheck<RedisHealthCheck>(RedisHealthCheck.Name);
    }
}

/// <summary>Healthy while the server answers.</summary>
internal sealed class RedisHealthCheck(RedisConnection connection) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "cache.redis";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var database = await connection.DatabaseAsync(cancellationToken).ConfigureAwait(false);
            var latency = await database.PingAsync().ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The server answered in {latency.TotalMilliseconds:0} ms.");
        }
        catch (Exception exception) when (exception is PrismRag.Abstractions.Errors.PortException or StackExchange.Redis.RedisException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy($"The server does not answer: {exception.Message}");
        }
    }
}
