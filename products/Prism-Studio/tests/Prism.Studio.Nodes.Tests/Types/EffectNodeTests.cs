using System.Text.Json;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests.Types;

/// <summary>T7.5: the nodes with an effect, on a bare workflow with stand-ins for the components that own the effects: each records its effect in
/// the ledger first, an effect that may have happened is repeated only where it is safe, and each writes its outputs.</summary>
public sealed class EffectNodeTests
{
    private static readonly RunActivationContext Run = new(new RunId("run_fx"), Acme, EnvironmentVariables.Empty) { InstanceId = "inst-fx" };

    private static NodeFactories WithEffects => new([.. FinalFactories, new ModelNodeFactory(), new CategorizeNodeFactory(), new HttpRequestNodeFactory(), new CodeNodeFactory(),
        new DocumentGeneratorNodeFactory()], NodesHarness.Containers, Catalogue);

    private static string Straight(string id, string type, object config) => Flow([Begin(), Node(id, type, config), Node("say", "message", new { text = "done" })],
        [Edge("begin", id), Edge(id, "say")]);

    [Fact]
    public async Task A_model_node_asks_once_with_its_output_schema_and_its_usage_counts()
    {
        var models = new Models(new ModelAnswer("""{"city":"Paris"}""", JsonElement.Parse("""{"city":"Paris"}"""), new NodeUsage(10, 4) { Cost = 0.01m }));
        var services = new Services { Models = models, Ledger = new Ledger() };

        var result = await RunAsync(Straight("ask", "model", new
        {
            model = "route:fast",
            instructions = "Be brief.",
            output = new { fields = new[] { new { name = "city", type = "string", description = "The city." } } },
        }), new AgentRunInput { Query = "Where is the Louvre?" }, services: services, factories: WithEffects, run: Run);

        var (call, prompt) = models.Calls.Should().ContainSingle().Subject;
        (prompt.Model, prompt.Instructions, prompt.Prompt, prompt.Feature).Should().Be(("route:fast", "Be brief.", "Where is the Louvre?", NodeEffects.ModelFeature));
        prompt.OutputSchema!.Value.GetProperty("required")[0].GetString().Should().Be("city");
        (call.NodeId, call.Step, call.IdempotencyKey).Should().Be(("ask", 2, "run_fx/ask/2/0"));
        result.Outputs("ask").GetProperty("structured").GetProperty("city").GetString().Should().Be("Paris");
        result.Events.OfType<NodeCompletedEvent>().Single(e => e.NodeId == "ask").Usage.Should().Be(new NodeUsage(10, 4) { Cost = 0.01m });
        services.Ledger.Completed.Should().Equal("run_fx/ask/2/0");
    }

    [Fact]
    public void A_model_nodes_output_is_text_its_schema_or_its_fields()
    {
        ModelNodeFactory.OutputSchema(JsonSerializer.SerializeToElement(new { })).Should().BeNull();
        ModelNodeFactory.OutputSchema(JsonSerializer.SerializeToElement(new { output = new { type = "text" } })).Should().BeNull();
        ModelNodeFactory.OutputSchema(JsonSerializer.SerializeToElement(new { output = new { schema = new { type = "array" } } }))!.Value.GetProperty("type").GetString().Should().Be("array");
        ModelNodeFactory.OutputSchema(JsonSerializer.SerializeToElement(new { output = new { fields = new[] { new { name = "n" } } } }))!.Value
            .GetProperty("properties").GetProperty("n").GetProperty("type").GetString().Should().Be("string");
    }

    [Fact]
    public async Task Categorize_takes_the_port_of_the_category_the_model_names_or_else()
    {
        var flow = Flow([Begin(), Node("sort", "categorize", new
            {
                categories = new object[] { new { name = "billing", description = "Money.", examples = new[] { "refund" } }, new { name = "tech" } },
            }), Node("money", "message", new { text = "m" }), Node("other", "message", new { text = "o" })],
            [Edge("begin", "sort"), Edge("sort", "money", "billing"), Edge("sort", "other", "else")]);

        var billed = await RunAsync(flow, new AgentRunInput { Query = "I want a refund" }, services: new Services { Models = new Models(Answer("BILLING", 0.9)) }, factories: WithEffects, run: Run);
        var lost = await RunAsync(flow, new AgentRunInput { Query = "Hello" }, services: new Services { Models = new Models(Answer("weather", 0.2)) }, factories: WithEffects, run: Run);

        billed.Completed.Should().Equal("begin:default", "sort:billing", "money:default");
        billed.Outputs("sort").GetProperty("category").GetString().Should().Be("billing");
        lost.Completed.Should().Equal("begin:default", "sort:else", "other:default");
        CategorizeNodeFactory.Instructions("Sort it.", CategorizeNodeFactory.Categories(JsonSerializer.SerializeToElement(new { categories = new[] { new { name = "a" } } })))
            .Should().StartWith("Sort it.").And.Contain("- a");

        static ModelAnswer Answer(string category, double confidence) =>
            new(category, JsonSerializer.SerializeToElement(new { category, confidence }), new NodeUsage(3, 1));
    }

    [Fact]
    public async Task An_http_node_sends_its_request_and_writes_status_body_and_headers()
    {
        var http = new Http(new HttpAnswer(201, """{"id":7}""", "application/json", new Dictionary<string, string> { ["X-Request"] = "r1" }));

        var result = await RunAsync(Straight("post", "http-request", new { method = "post", url = "https://api.example/orders", headers = new { Accept = "application/json" }, body = "{}", credential = "orders" }),
            services: new Services { Http = http, Ledger = new Ledger() }, factories: WithEffects, run: Run);

        var (call, request) = http.Calls.Should().ContainSingle().Subject;
        (request.Method, request.Url, request.Credential, request.Body).Should().Be(("POST", "https://api.example/orders", "orders", "{}"));
        request.Headers["Accept"].Should().Be("application/json");
        call.IdempotencyKey.Should().Be("run_fx/post/2/0");
        var outputs = result.Outputs("post");
        outputs.GetProperty("status").GetInt32().Should().Be(201);
        outputs.GetProperty("body").GetProperty("id").GetInt32().Should().Be(7);
        outputs.GetProperty("headers").GetProperty("X-Request").GetString().Should().Be("r1");
    }

    [Fact]
    public void A_body_is_json_where_the_response_is_or_the_node_asks_and_text_otherwise()
    {
        var json = new HttpAnswer(200, """{"a":1}""", "application/json", new Dictionary<string, string>());
        var text = new HttpAnswer(200, "plain", "text/plain", new Dictionary<string, string>());
        var lying = new HttpAnswer(200, "not json", "application/json", new Dictionary<string, string>());

        HttpRequestNodeFactory.Body(json, null).GetProperty("a").GetInt32().Should().Be(1);
        HttpRequestNodeFactory.Body(json, "text").GetString().Should().Be("""{"a":1}""");
        HttpRequestNodeFactory.Body(text, "auto").GetString().Should().Be("plain");
        HttpRequestNodeFactory.Body(lying, "auto").GetString().Should().Be("not json");
        FluentActions.Invoking(() => HttpRequestNodeFactory.Body(text, "json")).Should().Throw<NodeFailedException>();
    }

    [Fact]
    public async Task Code_runs_once_in_the_sandbox_and_a_run_begun_before_a_recovery_is_not_repeated_however_many_retries()
    {
        var sandbox = new Sandbox(new CodeAnswer(JsonElement.Parse("42"), "ok"));
        var ran = await RunAsync(Straight("calc", "code", new { language = "python", source = "def main(x): return x * 2", inputs = new { x = 21 }, sandbox = new { isolation = "VirtualMachine" } }),
            services: new Services { Sandbox = sandbox, Ledger = new Ledger() }, factories: WithEffects, run: Run);
        var begun = new Ledger { Begun = { "run_fx/calc/2/0" } };
        var uncertain = await RunAsync(Straight("calc", "code", new { source = "print(1)", onError = new { retries = 2, action = "branch" } }),
            services: new Services { Sandbox = sandbox, Ledger = begun }, factories: WithEffects, run: Run);
        var none = await RunAsync(Straight("calc", "code", new { source = "print(1)" }), factories: WithEffects, run: Run);

        sandbox.Calls.Should().ContainSingle().Which.Sandbox!.Value.GetProperty("isolation").GetString().Should().Be("VirtualMachine");
        ran.Outputs("calc").GetProperty("result").GetInt32().Should().Be(42);
        uncertain.Completed.Should().Contain("calc:error", "an effect that may have happened is handled by the node's policy");
        uncertain.Outputs("calc").GetProperty("error").GetProperty("attempts").GetInt32().Should().Be(1, "it is never retried");
        uncertain.Outputs("calc").GetProperty("error").GetProperty("code").GetString().Should().Be(NodeEffects.UncertainCode);
        none.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
    }

    [Fact]
    public async Task An_effect_safe_to_repeat_goes_on_after_a_recovery()
    {
        var http = new Http(new HttpAnswer(200, "again", "text/plain", new Dictionary<string, string>()));
        var begun = new Ledger { Begun = { "run_fx/get/2/0" } };

        var result = await RunAsync(Straight("get", "http-request", new { url = "https://api.example/x" }), services: new Services { Http = http, Ledger = begun }, factories: WithEffects, run: Run);

        http.Calls.Should().ContainSingle("a request with the key asks the target for the earlier answer");
        result.Outputs("get").GetProperty("body").GetString().Should().Be("again");
    }

    [Fact]
    public async Task A_document_is_kept_as_a_file_of_the_run_and_announced()
    {
        var blobs = new Blobs();

        var result = await RunAsync(Straight("doc", "document-generator", new { format = "markdown", fileName = "report", content = "# Hello {{sys.query}}" }),
            new AgentRunInput { Query = "Dana" }, services: new Services { Blobs = blobs, Ledger = new Ledger() }, factories: WithEffects, run: Run);
        var wrong = await RunAsync(Straight("doc", "document-generator", new { format = "odt", content = "x" }), services: new Services { Blobs = blobs }, factories: WithEffects, run: Run);

        var file = result.Outputs("doc").GetProperty("file");
        file.GetProperty("name").GetString().Should().Be("report.md");
        var key = file.GetProperty("blobKey").GetString()!;
        System.Text.Encoding.UTF8.GetString(blobs.Files[key]).Should().Be("# Hello Dana");
        result.Events.OfType<NodeAttachmentEvent>().Should().ContainSingle().Which.BlobKey.Should().Be(key);
        wrong.Failures.Should().ContainSingle().Which.Should().StartWith(DocumentGeneratorNodeFactory.FormatCode);
    }

    [Fact]
    public async Task Without_the_components_the_nodes_are_unavailable()
    {
        foreach (var (type, config) in new (string, object)[]
                 {
                     ("model", new { prompt = "p" }), ("categorize", new { categories = new[] { new { name = "a" } } }), ("http-request", new { url = "https://a.example" }),
                     ("document-generator", new { format = "txt", content = "x" }),
                 })
        {
            (await RunAsync(Straight("n", type, config), factories: WithEffects, run: Run)).Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable, type);
        }
    }

    private sealed class Models(ModelAnswer answer) : INodeModels
    {
        public List<(NodeCall Call, ModelPrompt Prompt)> Calls { get; } = [];

        public ValueTask<ModelAnswer> CompleteAsync(NodeCall call, ModelPrompt prompt, CancellationToken cancellationToken)
        {
            Calls.Add((call, prompt));
            return ValueTask.FromResult(answer);
        }
    }

    private sealed class Http(HttpAnswer answer) : INodeHttp
    {
        public List<(NodeCall Call, HttpCall Request)> Calls { get; } = [];

        public ValueTask<HttpAnswer> SendAsync(NodeCall call, HttpCall request, CancellationToken cancellationToken)
        {
            Calls.Add((call, request));
            return ValueTask.FromResult(answer);
        }
    }

    private sealed class Sandbox(CodeAnswer answer) : INodeSandbox
    {
        public List<CodeCall> Calls { get; } = [];

        public ValueTask<CodeAnswer> RunAsync(NodeCall call, CodeCall code, CancellationToken cancellationToken)
        {
            Calls.Add(code);
            return ValueTask.FromResult(answer);
        }
    }

    private sealed class Ledger : IRunEffectLedger
    {
        public HashSet<string> Begun { get; } = new(StringComparer.Ordinal);

        public List<string> Completed { get; } = [];

        public ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken) => ValueTask.FromResult(Begun.Add(key));

        public ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
        {
            Completed.Add(key);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Blobs : IRunBlobStore
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public ValueTask PutAsync(WorkspaceId workspace, string key, ReadOnlyMemory<byte> content, string mediaType, CancellationToken cancellationToken)
        {
            Files[key] = content.ToArray();
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string key, CancellationToken cancellationToken) => ValueTask.FromResult(Files.GetValueOrDefault(key));
    }

    private sealed class Services : IServiceProvider
    {
        public INodeModels? Models { get; init; }

        public INodeHttp? Http { get; init; }

        public INodeSandbox? Sandbox { get; init; }

        public IRunBlobStore? Blobs { get; init; }

        public Ledger? Ledger { get; init; }

        public object? GetService(Type serviceType) =>
            serviceType == typeof(INodeModels) ? Models
            : serviceType == typeof(INodeHttp) ? Http
            : serviceType == typeof(INodeSandbox) ? Sandbox
            : serviceType == typeof(IRunBlobStore) ? Blobs
            : serviceType == typeof(IRunEffectLedger) ? Ledger
            : null;
    }
}
