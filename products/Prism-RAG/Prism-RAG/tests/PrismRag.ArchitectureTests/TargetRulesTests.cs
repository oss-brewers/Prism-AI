namespace PrismRag.ArchitectureTests;

/// <summary>The target rules hold with their lists of known violations (work package C0.4).</summary>
public sealed class TargetRulesTests
{
    private static readonly Lazy<SourceTree> _tree = new(() => SourceTree.FromDisk(Product.SolutionRoot));

    private static string KnownPath => Path.Combine(Product.SolutionRoot, "tests", "PrismRag.ArchitectureTests", TargetRules.KnownFileName);

    public static TheoryData<string> RuleIds => [.. TargetRules.All.Select(rule => rule.Id)];

    [Theory]
    [MemberData(nameof(RuleIds))]
    public void Rule__finds_exactly_its_known_violations(string ruleId)
    {
        // PRISM_RAG_TARGETRULES_WRITE=1 regenerates the list from the code, once, when a rule is written.
        if (Environment.GetEnvironmentVariable("PRISM_RAG_TARGETRULES_WRITE") == "1")
        {
            File.WriteAllText(KnownPath, TargetRules.WriteKnown(_tree.Value));
        }

        var rule = TargetRules.All.Single(r => r.Id == ruleId);
        var known = TargetRules.ReadKnown(KnownPath);
        Assert.True(known.ContainsKey(ruleId), $"{TargetRules.KnownFileName} has no list for the rule '{ruleId}'.");

        var (added, stale) = TargetRules.Compare(rule.Find(_tree.Value), known[ruleId]);

        Assert.True(added.Count == 0, $"{rule.Description}: new violations, which no package may add:\n  {string.Join("\n  ", added)}");
        Assert.True(stale.Count == 0, $"{rule.Description}: the list has an entry that no longer violates; shorten {TargetRules.KnownFileName}:\n  {string.Join("\n  ", stale)}");
    }

    [Fact]
    public void Known_list__names_only_rules_that_exist()
    {
        var known = TargetRules.ReadKnown(KnownPath);
        Assert.Empty(known.Keys.Except(TargetRules.All.Select(r => r.Id), StringComparer.Ordinal));
    }

    [Fact]
    public void Seeded__a_knowledge_module_that_references_the_ai_project__is_found()
    {
        var tree = SourceTree.InMemory(new Dictionary<string, string>
        {
            ["src/Modules/Retrieval/PrismRag.Retrieval/PrismRag.Retrieval.csproj"] = """<Project><ItemGroup><ProjectReference Include="../../../BuildingBlocks/PrismRag.AI/PrismRag.AI.csproj" /></ItemGroup></Project>""",
            ["src/Modules/Agents/PrismRag.Agents/PrismRag.Agents.csproj"] = """<Project><ItemGroup><ProjectReference Include="../../../BuildingBlocks/PrismRag.AI/PrismRag.AI.csproj" /></ItemGroup></Project>""",
        });

        var found = TargetRules.All.Single(r => r.Id == "no-ai-reference").Find(tree).ToList();

        Assert.Equal(["src/Modules/Retrieval/PrismRag.Retrieval/PrismRag.Retrieval.csproj"], found);
    }

    [Fact]
    public void Seeded__a_kept_file_that_uses_the_identity_contracts__is_found()
    {
        var tree = SourceTree.InMemory(new Dictionary<string, string>
        {
            ["src/Modules/Memory/PrismRag.Memory/PrismRag.Memory.csproj"] = "<Project />",
            ["src/Modules/Memory/PrismRag.Memory/Application/Thing.cs"] = "using PrismRag.Identity.Contracts;\nnamespace X;",
            ["src/Modules/Memory/PrismRag.Memory/Application/Other.cs"] = "using PrismRag.Abstractions;\nnamespace X;",
        });

        var found = TargetRules.All.Single(r => r.Id == "no-leaving-contracts").Find(tree).ToList();

        Assert.Equal(["src/Modules/Memory/PrismRag.Memory/Application/Thing.cs"], found);
    }

    [Fact]
    public void Seeded__an_agent_framework_package__is_found()
    {
        var tree = SourceTree.InMemory(new Dictionary<string, string>
        {
            ["src/Plugins/Search/A/A.csproj"] = """<Project><ItemGroup><PackageReference Include="Microsoft.Agents.AI.Workflows" /></ItemGroup></Project>""",
            ["src/Plugins/Search/B/B.csproj"] = """<Project><ItemGroup><PackageReference Include="Npgsql" /></ItemGroup></Project>""",
        });

        Assert.Equal(["src/Plugins/Search/A/A.csproj"], TargetRules.All.Single(r => r.Id == "no-agent-framework").Find(tree));
    }

    [Fact]
    public void Compare__a_new_violation_and_a_stale_entry__are_both_reported()
    {
        var (added, stale) = TargetRules.Compare(["a", "c"], ["a", "b"]);

        Assert.Equal(["c"], added);
        Assert.Equal(["b"], stale);
    }
}
