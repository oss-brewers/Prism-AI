using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Knowledge;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Tests.Knowledge;

/// <summary>WP-5.7: the source registry (design 07, section 6.6; CTX-7) — exit criterion 4. Numbers are stable across steps; the same chunk has one
/// number however often it is supplied; the provider's and the tools' passages share one registry; the registry read after a restart is the same;
/// and the result lists every passage that reached the model.</summary>
[Trait("Category", "Component")]
public sealed class SourceRegistryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Numbers_are_stable_across_steps_and_a_chunk_supplied_twice_keeps_its_number()
    {
        await using var host = await HostAsync(a => a, ScriptedSteps.Answer("Done."));
        var run = await host.RunAsync("assistant", "Hello.", Ct);
        var registries = host.Services.GetRequiredService<ISourceRegistries>();

        var first = await (await registries.OpenAsync(host.Tenant, run.Result.Run, 0, Ct)).RegisterAsync("provider", "context", [Passage("a"), Passage("b")], [], Ct);
        var second = await (await registries.OpenAsync(host.Tenant, run.Result.Run, 1, Ct)).RegisterAsync("retrieve", "c1", [Passage("c"), Passage("a")], [], Ct);

        first.Select(s => (s.Number, s.Chunk, s.Step)).Should().Equal((1, "a", 0), (2, "b", 0));
        second.Select(s => (s.Number, s.Chunk, s.Step, s.Origin)).Should().Equal((3, "c", 1, "retrieve"), (1, "a", 0, "provider"));
        (await registries.ReadAsync(host.Tenant, run.Result.Run, Ct)).Select(s => s.Number).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task The_registry_read_after_a_restart_is_the_same_and_a_repeated_registration_keeps_its_numbers()
    {
        await using var host = await HostAsync(a => a, ScriptedSteps.Answer("Done."));
        var run = await host.RunAsync("assistant", "Hello.", Ct);
        var store = host.Services.GetRequiredService<IContextItemStore>();
        var before = new SourceRegistries(store, host.Time);
        await (await before.OpenAsync(host.Tenant, run.Result.Run, 0, Ct)).RegisterAsync("retrieve", "c1", [Passage("a"), Passage("b")], [new SourceDocument("ds", "doc-listed")], Ct);

        // Another process, after the first stopped: the registry is rebuilt from the journal, and the call run again keeps its numbers.
        var after = await new SourceRegistries(store, host.Time).OpenAsync(host.Tenant, run.Result.Run, 0, Ct);
        var again = await after.RegisterAsync("retrieve", "c1", [Passage("b"), Passage("a")], [], Ct);

        after.Sources.Select(s => (s.Number, s.Chunk)).Should().Equal((1, "a"), (2, "b"));
        again.Select(s => s.Number).Should().Equal(2, 1);
        after.FindDocument("doc-listed").Should().Be(new SourceDocument("ds", "doc-listed"), "the documents a listing showed survive too");
        after.FindDocument("doc-a").Should().Be(new SourceDocument("ds", "doc-a"));
        after.FindDocument("never-shown").Should().BeNull();
        (await store.ReadAsync(host.Tenant, run.Result.Run, Ct)).Count(i => i.ProviderKey.StartsWith("$sources:", StringComparison.Ordinal)).Should().Be(1, "a repeat records nothing new");
    }

    [Fact]
    public async Task The_providers_and_the_tools_passages_share_one_registry_and_the_result_lists_every_source()
    {
        var provider = new PassageProvider([Passage("a"), Passage("b")]);
        var tool = ToolFunctions.Create(async (ToolContext context) =>
        {
            var registry = await context.Services.GetRequiredService<ISourceRegistries>().OpenAsync(context.Tenant, context.Run, context.Step, context.Cancellation);
            var numbered = await registry.RegisterAsync("lookup", context.CallId, [Passage("b"), Passage("c")], [], context.Cancellation);
            return string.Join(", ", numbered.Select(n => $"[{n.Number}] {n.Chunk}"));
        }, "lookup");
        await using var host = await HostAsync(a => a.AddContextProvider(provider, new ContextProviderOptions { Key = "notes" }).AddTool(tool, ToolRisk.ReadOnly),
            ScriptedSteps.ToolCall("lookup", null, "c1"), ScriptedSteps.Answer("From [1] and [3]."));

        var run = await host.RunAsync("assistant", "What do we know?", Ct);

        run.Result.Sources.Select(s => (s.Number, s.Chunk, s.Origin, s.Step)).Should().Equal((1, "a", "notes", 0), (2, "b", "notes", 0), (3, "c", "lookup", 0));
        run.Result.Citations.Select(c => (c.Number, c.Source.Chunk)).Should().Equal((1, "a"), (3, "c"));
        host.Model("helper").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("[2] b, [3] c");
        var item = (await host.Services.GetRequiredService<IContextItemStore>().ReadAsync(host.Tenant, run.Result.Run, Ct)).Single(i => i.ProviderKey == "notes");
        KnowledgeSources.FromJson(item.Sources!.Value).Select(s => s.Number).Should().Equal([1, 2], "the provider handed its sources to the journal with its item");
    }

    [Fact]
    public void Sources_round_trip_through_the_form_the_journal_keeps()
    {
        var source = new SourceReference(4, "ds", "doc", "Doc.pdf", "chunk", [2, 3], System.Text.Json.JsonElement.Parse("""[{"page":2}]"""), 0.75, new Uri("https://example.com/doc"))
        {
            Step = 3,
            Origin = "retrieve",
        };

        KnowledgeSources.FromJson(KnowledgeSources.ToJson([source])).Should().Equal(source);
        KnowledgeSources.FromJson(System.Text.Json.JsonElement.Parse("""[{"number":"x"},{"dataset":"d"}, 3]""")).Should().BeEmpty();
        KnowledgeSources.FromJson(System.Text.Json.JsonElement.Parse("{}")).Should().BeEmpty();
        KnowledgeSources.Marker(7).Should().Be("[7]");
        var message = KnowledgeSources.Attach(new ChatMessage(ChatRole.User, "x"), [source]);
        KnowledgeSources.Of(message).Should().Equal(source);
        KnowledgeSources.Of(new ChatMessage(ChatRole.User, "y")).Should().BeEmpty();
        source.Should().NotBe(source with { Step = 4 });
        new SourcePassage("ds", "doc", "c") { Pages = [1] }.Should().Be(new SourcePassage("ds", "doc", "c") { Pages = [1] });
    }

    internal static SourcePassage Passage(string chunk) => new("ds", "doc-" + chunk, chunk) { DocumentName = "Doc " + chunk, Pages = [1], Score = 0.5 };

    internal static Task<AgentTestHost> HostAsync(Func<Prism.Agents.Definition.AgentBuilder, Prism.Agents.Definition.AgentBuilder> agent, params ScriptedResponse[] script) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("assistant", a => agent(a.WithInstructions("You answer from what you are given.").UseModel("scripted/helper")))
            .BuildAsync(Ct);

    /// <summary>A context provider that numbers its passages in the run's registry and hands their sources to the journal, as a knowledge source
    /// does.</summary>
    internal sealed class PassageProvider(IReadOnlyList<SourcePassage> passages) : AIContextProvider
    {
        protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
        {
            var registry = context.Agent.GetService<ISourceRegistry>()!;
            var numbered = await registry.RegisterAsync("notes", "context", passages, [], cancellationToken);
            var message = new ChatMessage(ChatRole.User, string.Join('\n', numbered.Select(n => $"[{n.Number}] passage {n.Chunk}")));
            return new AIContext { Messages = [KnowledgeSources.Attach(message, numbered)] };
        }
    }
}
