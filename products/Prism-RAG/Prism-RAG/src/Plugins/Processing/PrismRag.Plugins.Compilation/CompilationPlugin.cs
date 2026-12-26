using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Compilation;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(CompilationPlugin))]

namespace PrismRag.Plugins.Compilation;

/// <summary>The built-in knowledge compilers (design document 05, section 13.2; FR-KC-010…016): the tree of summaries, the page index, the mind map, the graph, the timeline, the wiki and the skills directory.</summary>
public sealed class CompilationPlugin() : PrismRagPluginBase(PluginId, "Built-in knowledge compilers", PortId.KnowledgeCompiler)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "compilation.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddKnowledgeCompiler<TreeCompiler>().AddKnowledgeCompiler<PageIndexCompiler>().AddKnowledgeCompiler<MindMapCompiler>()
            .AddKnowledgeCompiler<GraphCompiler>().AddKnowledgeCompiler<TimelineCompiler>()
            .AddKnowledgeCompiler<WikiCompiler>().AddKnowledgeCompiler<SkillsCompiler>();
    }
}
