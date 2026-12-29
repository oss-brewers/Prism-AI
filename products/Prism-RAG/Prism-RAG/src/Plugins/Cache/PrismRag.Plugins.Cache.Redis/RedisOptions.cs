using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Cache.Redis;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:cache.redis</c> and from
/// <c>Prism:Rag:Plugins:Cache:Options</c> and <c>Prism:Rag:Plugins:Leases:Options</c>.
/// </summary>
public sealed class RedisOptions
{
    /// <summary>The server, in the client's configuration form, such as <c>valkey:6379</c> or <c>cache:6380,ssl=true</c>.</summary>
    [Required]
    public string Configuration { get; set; } = "localhost:6379";

    /// <summary>A file that holds the server's password, such as a mounted secret.</summary>
    public string? PasswordFile { get; set; }

    /// <summary>What every key the platform writes begins with, so that one server can serve several deployments.</summary>
    [Required]
    public string KeyPrefix { get; set; } = "prismrag:";
}
