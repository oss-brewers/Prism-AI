using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Canvas;

[Trait("Category", "Unit")]
public sealed class VariableStoreTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_value_set_in_one_superstep__is_read_by_other_nodes_in_the_next__not_in_the_same()
    {
        JsonElement? sameStep = null;
        JsonElement? nextStep = null;
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> start = (message, _, _) => new(message);
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> writer = async (message, context, cancellationToken) =>
        {
            await new VariableStore(context).SetAsync(VariableScopes.Conversation, "tier", J.Of("gold"), cancellationToken);
            return message;
        };
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> sibling = async (message, context, cancellationToken) =>
        {
            sameStep = await new VariableStore(context).GetAsync(VariableScopes.Conversation, "tier", cancellationToken);
            return message;
        };
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> later = async (message, context, cancellationToken) =>
        {
            nextStep = await new VariableStore(context).GetAsync(VariableScopes.Conversation, "tier", cancellationToken);
            return message;
        };
        var (s, w, b, l) = (start.BindAsExecutor("start"), writer.BindAsExecutor("writer"), sibling.BindAsExecutor("sibling"), later.BindAsExecutor("later"));
        var workflow = new WorkflowBuilder(s).AddEdge(s, w).AddEdge(s, b).AddEdge(b, l).WithOutputFrom(l).Build();

        await using (var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "go", cancellationToken: Cancellation))
        {
            await foreach (var _ in run.WatchStreamAsync(Cancellation))
            {
            }
        }

        sameStep.Should().BeNull("a write is applied at the end of its superstep, so the nodes of one superstep see one snapshot");
        nextStep!.Value.GetString().Should().Be("gold");
    }

    [Fact]
    public async Task Scopes__are_isolated()
    {
        var read = new Dictionary<string, JsonElement?>();

        await Lockstep.RunAsync(
            async (context, cancellationToken) =>
            {
                var store = new VariableStore(context);
                await store.SetAsync(VariableScopes.Conversation, "x", J.Of(1), cancellationToken);
                await store.SetAsync(VariableScopes.System, "x", J.Of(2), cancellationToken);
                await store.SetOutputsAsync("x", J.Of(new { value = 3 }), cancellationToken);
                await store.SetAsync(VariableScopes.LoopOf("l1"), "x", J.Of(4), cancellationToken);
            },
            async (context, cancellationToken) =>
            {
                var store = new VariableStore(context);
                read["conv"] = await store.GetAsync(VariableScopes.Conversation, "x", cancellationToken);
                read["sys"] = await store.GetAsync(VariableScopes.System, "x", cancellationToken);
                read["nodes"] = await store.GetOutputsAsync("x", cancellationToken);
                read["loop:l1"] = await store.GetAsync(VariableScopes.LoopOf("l1"), "x", cancellationToken);
                read["loop:l2"] = await store.GetAsync(VariableScopes.LoopOf("l2"), "x", cancellationToken);
                read["env"] = await store.GetAsync(VariableScopes.Environment, "x", cancellationToken);
            });

        read["conv"]!.Value.GetInt32().Should().Be(1);
        read["sys"]!.Value.GetInt32().Should().Be(2);
        read["nodes"]!.Value.GetProperty("value").GetInt32().Should().Be(3);
        read["loop:l1"]!.Value.GetInt32().Should().Be(4);
        read["loop:l2"].Should().BeNull();
        read["env"].Should().BeNull();
    }

    [Fact]
    public async Task A_large_value__is_kept_in_the_blob_store_under_the_run__and_read_back_transparently()
    {
        var blobs = new InMemoryBlobStore();
        var run = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var large = J.Of(new { content = new string('x', 70_000), items = Enumerable.Range(0, 50).ToArray() });
        var small = J.Of(new { content = new string('y', 1_000) });
        JsonElement raw = default;
        JsonElement rawSmall = default;
        JsonElement? read = null;

        await Lockstep.RunAsync(
            async (context, cancellationToken) =>
            {
                var store = new VariableStore(context, blobs, run);
                await store.SetOutputsAsync("kb", large, cancellationToken);
                await store.SetOutputsAsync("small", small, cancellationToken);
            },
            async (context, cancellationToken) =>
            {
                raw = await context.ReadStateAsync<JsonElement>("kb", VariableScopes.Nodes, cancellationToken);
                rawSmall = await context.ReadStateAsync<JsonElement>("small", VariableScopes.Nodes, cancellationToken);
                read = await new VariableStore(context, blobs, run).GetOutputsAsync("kb", cancellationToken);
            });

        var key = raw.GetProperty("blob").GetProperty("key").GetString()!;
        key.Should().StartWith($"ws/{run.Workspace}/run/{run.Run}/variables/").And.EndWith(".json");
        raw.GetRawText().Length.Should().BeLessThan(1_000, "the state holds the handle, never the value");
        rawSmall.GetProperty("v").GetProperty("content").GetString().Should().HaveLength(1_000, "a value under 64 KiB stays inline");
        JsonElement.DeepEquals(read!.Value, large).Should().BeTrue();
        blobs.Count.Should().Be(1);
    }

    [Fact]
    public async Task A_large_value__without_a_blob_store__cannot_be_written()
    {
        var context = new FakeWorkflowContext();
        var store = new VariableStore(context);

        var act = async () => await store.SetAsync(VariableScopes.Nodes, "kb", J.Of(new string('x', VariableStore.InlineLimitBytes + 1)), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*65536 bytes*blob store*");
    }

    [Fact]
    public async Task A_blob_that_no_longer_has_its_hash__is_refused()
    {
        var blobs = new InMemoryBlobStore();
        var run = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var context = new FakeWorkflowContext();
        await new VariableStore(context, blobs, run).SetOutputsAsync("kb", J.Of(new string('x', 70_000)), Cancellation);
        var stored = await context.ReadStateAsync<JsonElement>("kb", VariableScopes.Nodes, Cancellation);
        var key = BlobKey.Parse(stored.GetProperty("blob").GetProperty("key").GetString()!);
        await blobs.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("\"tampered\"")), null, Cancellation);

        var act = async () => await new VariableStore(context, blobs, run).GetOutputsAsync("kb", Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*hash*");
    }

    [Theory]
    [InlineData(NodeValueTypes.String, "\"\"")]
    [InlineData(NodeValueTypes.Number, "0")]
    [InlineData(NodeValueTypes.Boolean, "false")]
    [InlineData(NodeValueTypes.Object, "{}")]
    [InlineData(NodeValueTypes.Array, "[]")]
    [InlineData(NodeValueTypes.Any, "null")]
    public async Task A_missing_key__gives_the_typed_default__or_an_error__by_policy(string type, string expected)
    {
        var store = new VariableStore(new FakeWorkflowContext());

        var value = await store.GetAsync(VariableScopes.Conversation, "missing", type, MissingVariablePolicy.Default, Cancellation);
        var act = async () => await store.GetAsync(VariableScopes.Conversation, "missing", type, MissingVariablePolicy.Error, Cancellation);

        value.GetRawText().Should().Be(expected);
        (await act.Should().ThrowAsync<VariableNotFoundException>()).Which.Key.Should().Be("missing");
    }

    [Fact]
    public async Task A_present_key__is_given_whatever_the_policy()
    {
        var context = new FakeWorkflowContext();
        await context.SetAsync(VariableScopes.Conversation, "tier", "gold");

        var value = await new VariableStore(context).GetAsync(VariableScopes.Conversation, "tier", NodeValueTypes.String, MissingVariablePolicy.Error, Cancellation);

        value.GetString().Should().Be("gold");
    }

    [Fact]
    public async Task A_value_must_be_defined__and_a_scope_and_key_named()
    {
        var store = new VariableStore(new FakeWorkflowContext());

        await FluentActions.Awaiting(() => store.SetAsync("conv", "x", default, Cancellation).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => store.SetAsync(" ", "x", J.Of(1), Cancellation).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => store.GetAsync("conv", "", Cancellation).AsTask()).Should().ThrowAsync<ArgumentException>();
    }
}

[Trait("Category", "Unit")]
public sealed class ReferenceParserTests
{
    [Fact]
    public void A_simple_reference__is_the_whole_value()
    {
        var parsed = ReferenceParser.Parse("{{sys.query}}");

        parsed.Whole.Should().NotBeNull();
        parsed.Whole!.Root.Should().Be("sys");
        parsed.Whole.Name.Should().Be("query");
        parsed.Whole.Position.Should().Be(2);
        parsed.IsTemplate.Should().BeTrue();
        parsed.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{{kb.results[0].content}}", "kb", "kb.results[0].content", 3)]
    [InlineData("{{ answer.content }}", "answer", "answer.content", 1)]
    [InlineData("{{- item -}}", "item", "item", 0)]
    [InlineData("{{order-api.body.items[12]}}", "order-api", "order-api.body.items[12]", 3)]
    public void Nested_and_indexed_paths__are_read(string text, string root, string written, int segments)
    {
        var reference = ReferenceParser.Parse(text).Whole!;

        reference.Root.Should().Be(root);
        reference.Text.Should().Be(written);
        reference.Path.Should().HaveCount(segments);
        reference.ToString().Should().Be($"{{{{{written}}}}}");
    }

    [Fact]
    public void A_quoted_index__is_a_property()
    {
        var reference = ReferenceParser.Parse("""{{kb.results["first title"]}}""").Whole!;

        reference.Path[1].Should().Be(new PropertySegment("first title"));
        reference.Path.OfType<IndexSegment>().Should().BeEmpty();
    }

    [Fact]
    public void References_among_text__are_found_in_order__with_their_positions()
    {
        var parsed = ReferenceParser.Parse("Q: {{sys.query}} R: {{kb.formalized_content}}");

        parsed.Whole.Should().BeNull();
        parsed.References.Select(reference => reference.Text).Should().Equal("sys.query", "kb.formalized_content");
        parsed.References.Select(reference => reference.Position).Should().Equal(5, 22);
    }

    [Fact]
    public void A_reference_with_a_filter__is_not_the_whole_value__and_filter_arguments_are_references()
    {
        var parsed = ReferenceParser.Parse("{{ sys.query | default: conv.fallback | truncate: 80 }}");

        parsed.Whole.Should().BeNull();
        parsed.References.Select(reference => reference.Text).Should().Equal("sys.query", "conv.fallback");
    }

    [Fact]
    public void Tags__are_read__and_the_names_a_template_binds_are_not_references()
    {
        var parsed = ReferenceParser.Parse("""
            {% if conv.tier == "gold" and sys.conversation_turns > 2 %}VIP{% endif %}
            {% for r in kb.results limit: 3 %}{{ r.title }} {{ forloop.index }}{% endfor %}
            {% assign n = sys.query | size %}{{ n }}
            {% capture body %}{{ answer.content }}{% endcapture %}{{ body }}
            """);

        parsed.References.Select(reference => reference.Text).Should().Equal("conv.tier", "sys.conversation_turns", "kb.results", "sys.query", "answer.content");
        parsed.Errors.Should().BeEmpty();
    }

    [Fact]
    public void A_raw_block__escapes_its_braces__and_a_comment_is_skipped()
    {
        var parsed = ReferenceParser.Parse("{% raw %}{{not.a.reference}}{% endraw %} {% comment %}{{nor.this}}{% endcomment %} {{sys.query}}");

        parsed.References.Should().ContainSingle().Which.Text.Should().Be("sys.query");
        parsed.Whole.Should().BeNull();
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("a { brace } and {single}")]
    [InlineData("")]
    public void Plain_text__has_nothing_to_resolve(string text)
    {
        var parsed = ReferenceParser.Parse(text);

        parsed.IsTemplate.Should().BeFalse();
        parsed.References.Should().BeEmpty();
        parsed.Errors.Should().BeEmpty();
    }

    [Fact]
    public void A_literal__is_output_without_a_reference()
    {
        var parsed = ReferenceParser.Parse("{{ 'text' }} {{ 42 }} {{ true }}");

        parsed.References.Should().BeEmpty();
        parsed.Errors.Should().BeEmpty();
        parsed.IsTemplate.Should().BeTrue();
    }

    [Theory]
    [InlineData("Hello {{sys.query", 6, "not closed")]
    [InlineData("Hello {% if x", 6, "not closed")]
    [InlineData("{{ }}", 0, "no reference")]
    [InlineData("{{a..b}}", 3, "must follow the dot")]
    [InlineData("{{a.}}", 3, "must follow the dot")]
    [InlineData("{{a[x]}}", 3, "neither a whole number")]
    [InlineData("{{a[1}}", 3, "not closed")]
    [InlineData("{{a$b}}", 3, "cannot appear")]
    [InlineData("{{ 'open }}", 3, "not closed")]
    [InlineData("{% raw %}{{x}}", 0, "endraw")]
    public void A_malformed_reference__is_reported_with_its_position(string text, int position, string message)
    {
        var parsed = ReferenceParser.Parse(text);

        parsed.Errors.Should().ContainSingle();
        parsed.Errors[0].Position.Should().Be(position);
        parsed.Errors[0].Message.Should().Contain(message);
        parsed.Whole.Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class ReferenceResolverTests
{
    private static readonly CanvasDocument _document = Stubs.Agent(
        """{"conversation":[{"key":"tier","type":"string","default":"standard"},{"key":"count","type":"number"}],"environment":[{"key":"API_KEY","secret":true},{"key":"REGION"}]}""",
        """{"id":"begin","type":"begin"}""",
        string.Empty);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ReferenceResolver Resolver(FakeWorkflowContext context, string? loop = null, string? item = null, EnvironmentVariables? environment = null) =>
        new(new VariableStore(context), environment ?? new EnvironmentVariables(new Dictionary<string, string> { ["API_KEY"] = "s3cret", ["REGION"] = "eu" }, ["API_KEY"]), new CanvasNodePlacement(_document, "n", loop, item), new TemplateRenderer());

    private static async Task<FakeWorkflowContext> ContextAsync()
    {
        var context = new FakeWorkflowContext();
        await context.SetAsync(VariableScopes.System, "query", "Where is my order?");
        await context.SetAsync(VariableScopes.System, "conversation_turns", 3);
        await context.SetAsync(VariableScopes.Nodes, "kb", new { formalized_content = "Doc A", results = new[] { new { title = "A", score = 0.9 }, new { title = "B", score = 0.5 } } });
        await context.SetAsync(VariableScopes.LoopOf("l1"), "index", 2);
        await context.SetAsync(VariableScopes.ItemOf("it"), VariableScopes.ItemKey, new { name = "file.pdf", size = 10 });
        return context;
    }

    [Fact]
    public async Task A_whole_reference__takes_the_value_with_its_type()
    {
        var resolver = Resolver(await ContextAsync());

        (await resolver.ResolveTextAsync("{{sys.conversation_turns}}", Cancellation)).GetInt32().Should().Be(3);
        (await resolver.ResolveTextAsync("{{kb.results}}", Cancellation)).GetArrayLength().Should().Be(2);
        (await resolver.ResolveTextAsync("{{ kb.results[1].score }}", Cancellation)).GetDouble().Should().Be(0.5);
        (await resolver.ResolveTextAsync("{{kb.results.size}}", Cancellation)).GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task A_template__renders_its_references_as_text()
    {
        var resolver = Resolver(await ContextAsync());

        var text = await resolver.ResolveTextAsync("Q: {{sys.query}} | {% for r in kb.results %}{{ r.title }}{% endfor %} | {{ conv.tier | upcase }}", Cancellation);

        text.GetString().Should().Be("Q: Where is my order? | AB | STANDARD");
    }

    [Fact]
    public async Task What_has_no_value__resolves_to_null__and_renders_as_nothing()
    {
        var resolver = Resolver(await ContextAsync());

        (await resolver.ResolveTextAsync("{{ghost.content}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        (await resolver.ResolveTextAsync("{{kb.results[9].title}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        (await resolver.ResolveTextAsync("{{kb.formalized_content.deeper}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        (await resolver.ResolveTextAsync("{{sys.user_id}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        (await resolver.ResolveTextAsync("[{{ghost.content}}]", Cancellation)).GetString().Should().Be("[]");
    }

    [Fact]
    public async Task A_conversation_variable_without_a_value__takes_its_declared_default()
    {
        var context = await ContextAsync();
        var resolver = Resolver(context);

        (await resolver.ResolveTextAsync("{{conv.tier}}", Cancellation)).GetString().Should().Be("standard");
        (await resolver.ResolveTextAsync("{{conv.count}}", Cancellation)).GetInt32().Should().Be(0);
        (await resolver.ResolveTextAsync("{{conv.undeclared}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        await context.SetAsync(VariableScopes.Conversation, "tier", "gold");
        (await resolver.ResolveTextAsync("{{conv.tier}}", Cancellation)).GetString().Should().Be("gold");
    }

    [Fact]
    public async Task An_environment_variable__comes_from_memory__and_one_without_a_value_fails()
    {
        var resolver = Resolver(await ContextAsync());

        (await resolver.ResolveTextAsync("Bearer {{env.API_KEY}}", Cancellation)).GetString().Should().Be("Bearer s3cret");
        (await resolver.ResolveTextAsync("{{env.REGION}}", Cancellation)).GetString().Should().Be("eu");
        var act = async () => await resolver.ResolveTextAsync("{{env.MISSING}}", Cancellation);
        (await act.Should().ThrowAsync<VariableNotFoundException>()).Which.Scope.Should().Be(VariableScopes.Environment);
    }

    [Fact]
    public async Task Loop_and_item__read_the_scopes_of_the_containers_that_hold_the_node()
    {
        var context = await ContextAsync();

        (await Resolver(context, loop: "l1").ResolveTextAsync("{{loop.index}}", Cancellation)).GetInt32().Should().Be(2);
        (await Resolver(context, item: "it").ResolveTextAsync("{{item.name}}", Cancellation)).GetString().Should().Be("file.pdf");
        (await Resolver(context, item: "it").ResolveTextAsync("{{item}}", Cancellation)).GetProperty("size").GetInt32().Should().Be(10);
        (await Resolver(context, item: "it").ResolveTextAsync("{{ item.name }} at {{ loop.index }}", Cancellation)).GetString().Should().Be("file.pdf at ");
        (await Resolver(context).ResolveTextAsync("{{loop.index}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
        (await Resolver(context).ResolveTextAsync("{{item.name}}", Cancellation)).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_configuration__is_resolved_value_by_value()
    {
        var resolver = Resolver(await ContextAsync());
        var config = J.Parse("""{"query":"{{sys.query}}","topN":"{{sys.conversation_turns}}","headers":{"X-Region":"{{env.REGION}}"},"list":["{{kb.results[0].title}}",7,true,null],"plain":"no references"}""");

        var resolved = await resolver.ResolveValueAsync(config, Cancellation);

        resolved.GetProperty("query").GetString().Should().Be("Where is my order?");
        resolved.GetProperty("topN").GetInt32().Should().Be(3);
        resolved.GetProperty("headers").GetProperty("X-Region").GetString().Should().Be("eu");
        resolved.GetProperty("list").GetRawText().Should().Be("""["A",7,true,null]""");
        resolved.GetProperty("plain").GetString().Should().Be("no references");
    }

    [Fact]
    public async Task A_malformed_text__fails_with_a_template_error()
    {
        var resolver = Resolver(await ContextAsync());

        var act = async () => await resolver.ResolveTextAsync("{{sys.query", Cancellation);

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.SyntaxCode);
    }

    [Fact]
    public async Task A_reference_object__resolves_directly()
    {
        var resolver = Resolver(await ContextAsync());

        var value = await resolver.ResolveAsync(new VariableReference("kb", [new PropertySegment("results"), new IndexSegment(0), new PropertySegment("title")], 0), Cancellation);
        var rendered = await resolver.RenderAsync("{{ kb.formalized_content }}!", Cancellation);
        var scopeOnly = await resolver.ResolveAsync(new VariableReference("env", [], 0), Cancellation);

        value.GetString().Should().Be("A");
        rendered.Should().Be("Doc A!");
        scopeOnly.ValueKind.Should().Be(JsonValueKind.Null);
    }
}
