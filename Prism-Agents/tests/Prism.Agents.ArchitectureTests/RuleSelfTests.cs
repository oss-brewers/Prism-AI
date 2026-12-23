#pragma warning disable FIXTURE001 // the experimental fixture is the violation under test
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Prism.Agents.Tenancy;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4, "each rule has been seen to fail on a deliberate violation": every rule of <see cref="Rules"/> applied to a violation made
/// for it. The violations are the fixture types below, so the proof is repeated on every build rather than once in a throw-away branch.</summary>
[Trait("Category", "Unit")]
public sealed class RuleSelfTests
{
    private static readonly ProjectRule CoreRow = SolutionModel.Table["Prism.Agents"];

    [Fact]
    public void A_reference_outside_the_row_is_reported()
    {
        var declared = new DeclaredReferences("Prism.Agents", ["Prism.Agents.Stores.PostgreSql"], ["Npgsql", "Microsoft.Extensions.AI", "Microsoft.Extensions.Logging.Abstractions"]);
        Rules.References(declared, CoreRow).Should().BeEquivalentTo(
            "Prism.Agents references the project Prism.Agents.Stores.PostgreSql, which its row does not allow",
            "Prism.Agents references the package Npgsql, which its row does not allow");
        Rules.References(declared with { Project = "Prism.Agents.Unknown" }, null).Should().ContainSingle().Which.Should().Contain("has no row");
    }

    [Fact]
    public void A_core_reference_to_an_adapter_is_reported()
    {
        Rules.CoreReferencesNoAdapter("Prism.Agents", [new AssemblyName("Prism.Agents.Abstractions"), new AssemblyName("Prism.Agents.Mcp"), new AssemblyName("System.Runtime")], [.. SolutionModel.Core])
            .Should().Equal("the core project Prism.Agents references the adapter Prism.Agents.Mcp");
    }

    [Fact]
    public void A_provider_SDK_a_tokenizer_or_another_project_s_package_is_reported()
    {
        var declared = new DeclaredReferences("Prism.Agents.Tools", [], ["Anthropic", "Microsoft.ML.Tokenizers", "PrismAI.Workflow.Abstractions", "PrismAI.RAG.Client"]);
        Rules.ForbiddenAndOwnedPackages(declared, SolutionModel.ForbiddenPackages, SolutionModel.OnlyIn).Should().HaveCount(4);
        Rules.ForbiddenAndOwnedPackages(declared with { Project = "Prism.Agents.PrismWorkflow", Packages = ["PrismAI.Workflow"] }, SolutionModel.ForbiddenPackages, SolutionModel.OnlyIn)
            .Should().BeEmpty();
    }

    [Fact]
    public void A_type_that_duplicates_a_framework_abstraction_or_a_provider_type_in_a_signature_is_reported()
    {
        Rules.FrameworkAbstractionsOnly([typeof(Fixtures.IChatClient), typeof(Fixtures.UsesProviderType)]).Should().HaveCount(2)
            .And.Contain(v => v.Contains("duplicates the framework abstraction IChatClient", StringComparison.Ordinal))
            .And.Contain(v => v.Contains("uses the provider type Anthropic.Messages", StringComparison.Ordinal));
    }

    [Fact]
    public void Reflection_over_internals_and_internals_given_away_are_reported()
    {
        Rules.NoFrameworkInternals("x.cs", "typeof(ChatClientAgent).GetField(\"_x\", BindingFlags.NonPublic | BindingFlags.Instance)").Should().ContainSingle();
        Rules.NoFrameworkInternals("y.cs", "[UnsafeAccessor(UnsafeAccessorKind.Field)]").Should().ContainSingle();
        Rules.InternalsVisibleOnlyToTests(typeof(RuleSelfTests).Assembly).Should().Contain(v => v.Contains("Microsoft.Agents.AI", StringComparison.Ordinal));
    }

    [Fact]
    public void A_prerelease_package_and_an_experimental_surface_are_reported()
    {
        Rules.NoPrereleasePackages("Prism.Agents", [("Microsoft.Agents.AI.Hosting.A2A", "1.0.0-preview.1"), ("PrismAI.Gateway", "1.0.0-alpha.1"), ("Npgsql", "10.0.4")])
            .Should().Equal("Prism.Agents depends on the prerelease package Microsoft.Agents.AI.Hosting.A2A 1.0.0-preview.1");
        Rules.NoExperimentalSurface([typeof(Fixtures.ExperimentalThing), typeof(Fixtures.UsesExperimental)]).Should().HaveCount(2);
        Rules.ExperimentalSuppressions("src/P/A.cs", "#pragma warning disable MAAI001", []).Should().ContainSingle();
        Rules.ExperimentalSuppressions("src/P/Compaction.cs", "#pragma warning disable MAAI001", ["P/Compaction.cs"]).Should().BeEmpty();
    }

    [Fact]
    public void An_asynchronous_method_without_a_token_or_the_Async_name_or_async_void_is_reported()
    {
        Rules.AsyncSignatures([typeof(Fixtures.BadAsync)]).Should().BeEquivalentTo(
            "Prism.Agents.ArchitectureTests.Fixtures.BadAsync.RunAsync returns Task and does not end with a CancellationToken",
            "Prism.Agents.ArchitectureTests.Fixtures.BadAsync.Fetch returns ValueTask`1 and is not named …Async",
            "Prism.Agents.ArchitectureTests.Fixtures.BadAsync.Fire is async void");
        Rules.AsyncSignatures([typeof(Fixtures.GoodAsync)]).Should().BeEmpty();
    }

    [Fact]
    public void A_store_method_without_the_tenant_first_is_reported()
    {
        Rules.TenantFirst([typeof(Fixtures.IBadStore)], typeof(TenantId), typeof(Fixtures.ManagementScope)).Should().Equal("IBadStore.GetAsync does not take the tenant as its first argument");
    }

    [Fact]
    public void A_management_scope_outside_the_readers_or_reachable_from_the_runner_is_reported()
    {
        Rules.ManagementScopeConfined([typeof(Fixtures.IManagementReader), typeof(Fixtures.SneakyReader), typeof(Fixtures.IAgentRunner)], typeof(Fixtures.ManagementScope),
                ["IManagementReader"], typeof(Fixtures.IAgentRunner))
            .Should().HaveCount(2)
            .And.Contain(v => v.Contains("SneakyReader is not a management reader", StringComparison.Ordinal))
            .And.Contain(v => v.Contains("reaches the management reader IManagementReader from IAgentRunner", StringComparison.Ordinal));
    }

    [Fact]
    public void Starting_a_process_loading_an_assembly_or_compiling_code_is_reported()
    {
        Rules.NoDynamicCode("z.cs", "Process.Start(\"sh\"); Assembly.LoadFrom(p); CSharpScript.EvaluateAsync(code);").Should().HaveCount(3);
    }
}
