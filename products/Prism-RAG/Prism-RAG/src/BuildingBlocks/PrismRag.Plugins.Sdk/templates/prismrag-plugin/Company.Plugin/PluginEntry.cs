using Company.Plugin;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
#if (kind == "tool" || kind == "node")
using PrismRag.Abstractions.Agents;
#endif

[assembly: PrismRagPlugin(typeof(PluginEntry))]

namespace Company.Plugin;

/// <summary>The entry point of the plugin. The host creates it once, reads its manifest and lets it register.</summary>
#if (kind == "search-index")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.SearchIndex)
#elif (kind == "blob")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.BlobStore)
#elif (kind == "queue")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.JobQueue)
#elif (kind == "model")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.ModelProvider)
#elif (kind == "parser")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.DocumentParser)
#elif (kind == "chunker")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.Chunker)
#elif (kind == "connector")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.Connector)
#elif (kind == "channel")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.Channel)
#elif (kind == "tool")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.AgentTool)
#elif (kind == "node")
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.WorkflowNode)
#else
public sealed class PluginEntry() : PrismRagPluginBase(PluginId, "Company.Plugin", PortId.Sandbox)
#endif
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "company.plugin";
#if (kind == "search-index" || kind == "blob" || kind == "queue" || kind == "sandbox")

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:&lt;Port&gt;:Provider</c>.</summary>
    public const string ProviderKey = "plugin-key";
#endif

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
#if (kind == "search-index")
        builder.AddSearchIndexProvider<Implementation>(ProviderKey);
#elif (kind == "blob")
        builder.AddBlobStore<Implementation>(ProviderKey);
#elif (kind == "queue")
        builder.AddJobQueue<Implementation>(ProviderKey);
#elif (kind == "model")
        builder.AddModelProvider<Implementation>();
#elif (kind == "parser")
        builder.AddDocumentParser<Implementation>();
#elif (kind == "chunker")
        builder.AddChunker<Implementation>();
#elif (kind == "connector")
        builder.AddConnector<Implementation>();
#elif (kind == "channel")
        builder.AddChannel<Implementation>();
#elif (kind == "tool")
        builder.AddToolProvider<Implementation>();
#elif (kind == "node")
        builder.AddNodeFactory<Implementation>();
#else
        builder.AddCodeSandbox<Implementation>(ProviderKey);
#endif
    }
}