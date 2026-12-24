namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: each project references only what its row of the reference table allows (design 01, section 3, rules 1 to 3; EXT-1, EXT-2).</summary>
[Trait("Category", "Unit")]
public sealed class PackageDependencyRuleTests
{
    [Fact]
    public void Each_project_references_only_what_its_row_allows()
    {
        SolutionModel.SourceProjects.SelectMany(p => Rules.References(SolutionModel.Declared(p), SolutionModel.Table.GetValueOrDefault(p))).Should().BeEmpty();
    }

    [Fact]
    public void The_core_references_no_adapter()
    {
        var core = SolutionModel.Assemblies.Where(a => SolutionModel.Core.Contains(a.GetName().Name!)).ToList();
        core.Should().HaveCount(2);
        core.SelectMany(a => Rules.CoreReferencesNoAdapter(a.GetName().Name!, a.GetReferencedAssemblies(), [.. SolutionModel.Core])).Should().BeEmpty();
    }

    [Fact]
    public void No_project_references_a_model_provider_s_SDK_or_a_tokenizer_and_owned_packages_stay_with_their_owner()
    {
        SolutionModel.SourceProjects.SelectMany(p => Rules.ForbiddenAndOwnedPackages(SolutionModel.Declared(p), SolutionModel.ForbiddenPackages, SolutionModel.OnlyIn))
            .Should().BeEmpty();
        SolutionModel.OnlyIn.Should().ContainKey("PrismAI.RAG.Client").WhoseValue.Should().Equal("Prism.Agents.PrismRag");
        SolutionModel.OnlyIn.Should().ContainKey("PrismAI.Workflow*").WhoseValue.Should().Equal("Prism.Agents.PrismWorkflow");
    }

    [Fact]
    public void The_core_references_no_vector_store_and_no_embedding_package()
    {
        // WP-5.4 (design 07, section 5; MEM-5): long-term memory is a context provider with a scope, and the core carries no storage for it.
        string[] stores = ["VectorData", "Qdrant", "Pgvector", "Pinecone", "Weaviate", "Milvus", "Chroma", "SemanticKernel", "Embedding", "Faiss", "Lucene", "Elastic"];
        var core = SolutionModel.Core.SelectMany(p => SolutionModel.Declared(p).Packages).ToList();
        core.Where(p => stores.Any(s => p.Contains(s, StringComparison.OrdinalIgnoreCase))).Should().BeEmpty();
        SolutionModel.Assemblies.Where(a => SolutionModel.Core.Contains(a.GetName().Name!)).SelectMany(a => a.GetReferencedAssemblies()).Select(r => r.Name!)
            .Where(n => stores.Any(s => n.Contains(s, StringComparison.OrdinalIgnoreCase))).Should().BeEmpty();
    }

    [Fact]
    public void No_core_assembly_references_a_provider_SDK_through_another_package()
    {
        var core = SolutionModel.Assemblies.Where(a => SolutionModel.Core.Contains(a.GetName().Name!));
        core.SelectMany(a => a.GetReferencedAssemblies()).Select(r => r.Name!)
            .Where(n => Rules.ProviderNamespaces.Any(p => n == p || n.StartsWith(p + ".", StringComparison.Ordinal))).Should().BeEmpty();
    }
}
