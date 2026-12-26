using System.Diagnostics;
using System.Diagnostics.Metrics;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Plugins.Sdk;

/// <summary>
/// The names a plugin emits telemetry under. The host listens to every source and meter whose name starts
/// with <see cref="Prefix"/>, so a plugin that uses these helpers is traced and measured without any
/// configuration of its own.
/// </summary>
public static class PluginTelemetry
{
    /// <summary>What every activity source and meter of a plugin starts with.</summary>
    public const string Prefix = "Prism.Rag.Plugin.";

    /// <summary>The wildcard a host subscribes to, to hear every plugin.</summary>
    public const string Wildcard = Prefix + "*";

    /// <summary>The name of the activity source and of the meter of a plugin: <c>PrismRag.Plugin.&lt;id&gt;</c>.</summary>
    public static string SourceName(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        return Prefix + pluginId;
    }

    /// <summary>Creates the activity source of a plugin. The plugin keeps it for its lifetime.</summary>
    public static ActivitySource CreateActivitySource(PluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return new ActivitySource(SourceName(manifest.Id), manifest.Version.ToString());
    }

    /// <summary>Creates the meter of a plugin. The plugin keeps it for its lifetime.</summary>
    public static Meter CreateMeter(PluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return new Meter(SourceName(manifest.Id), manifest.Version.ToString());
    }
}
