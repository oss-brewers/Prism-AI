using Microsoft.Extensions.AI;

namespace Prism.Studio.ArchitectureTests;

/// <summary>STU-PLT-1, as the built assemblies show it (design 01, section 3, rules 7 and 9), with companions that compile an offending
/// assembly in memory and expect the rule to fail.</summary>
public sealed class StudioRunsNothingTests
{
    [Fact]
    public void Every_studio_assembly_is_scanned() =>
        AssemblyRules.StudioAssemblies().Select(a => a.GetName().Name).Should().Contain("Prism.Studio.Abstractions");

    [Fact]
    public void The_node_pack_is_scanned_it_holds_no_model_client_no_agent_loop_and_no_sandbox_of_its_own() =>
        AssemblyRules.StudioAssemblies().Select(a => a.GetName().Name).Should().Contain(["Prism.Studio.Nodes", "Prism.Studio.Canvas"]);

    [Fact]
    public void No_studio_type_is_a_model_client_a_run_loop_a_sandbox_or_a_search_index() =>
        AssemblyRules.StudioRunsNothing(AssemblyRules.StudioAssemblies()).Should().BeEmpty();

    [Fact]
    public void A_type_that_implements_a_chat_client_fails_the_rule()
    {
        var offending = InMemoryAssembly.Compile("""
            using Microsoft.Extensions.AI;
            public sealed class MyClient : IChatClient
            {
                public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(System.Collections.Generic.IEnumerable<ChatMessage> m, ChatOptions? o = null, System.Threading.CancellationToken c = default) => throw new System.NotImplementedException();
                public System.Collections.Generic.IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(System.Collections.Generic.IEnumerable<ChatMessage> m, ChatOptions? o = null, System.Threading.CancellationToken c = default) => throw new System.NotImplementedException();
                public object? GetService(System.Type t, object? k = null) => null;
                public void Dispose() { }
            }
            """, typeof(IChatClient));
        AssemblyRules.StudioRunsNothing([offending]).Should().ContainSingle().Which.Should().Contain("IChatClient");
    }

    [Fact]
    public void A_type_that_implements_an_embedding_generator_fails_the_rule()
    {
        var offending = InMemoryAssembly.Compile("""
            using Microsoft.Extensions.AI;
            public sealed class MyEmbedder : IEmbeddingGenerator<string, Embedding<float>>
            {
                public System.Threading.Tasks.Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(System.Collections.Generic.IEnumerable<string> v, EmbeddingGenerationOptions? o = null, System.Threading.CancellationToken c = default) => throw new System.NotImplementedException();
                public object? GetService(System.Type t, object? k = null) => null;
                public void Dispose() { }
            }
            """, typeof(IChatClient));
        AssemblyRules.StudioRunsNothing([offending]).Should().ContainSingle();
    }

    [Fact]
    public void A_type_named_like_a_run_host_interface_fails_the_rule()
    {
        // The rule matches by name, so a stand-in interface of the same full name is enough to prove it.
        var offending = InMemoryAssembly.Compile("""
            namespace Prism.Agents { public interface IRunHost { } }
            public sealed class MyHost : Prism.Agents.IRunHost { }
            """);
        AssemblyRules.StudioRunsNothing([offending]).Should().ContainSingle();
    }

    [Fact]
    public void Domain_types_are_plain() => AssemblyRules.DomainIsPlain(AssemblyRules.StudioAssemblies()).Should().BeEmpty();

    [Fact]
    public void A_domain_type_that_uses_a_component_fails_rule_9()
    {
        var offending = InMemoryAssembly.Compile("""
            namespace Prism.Gateway { public sealed class ModelRequest { } }
            namespace Prism.Studio.Apps.Domain { public sealed class Session { public Prism.Gateway.ModelRequest? Request { get; set; } } }
            """);
        AssemblyRules.DomainIsPlain([offending]).Should().NotBeEmpty();
    }
}
