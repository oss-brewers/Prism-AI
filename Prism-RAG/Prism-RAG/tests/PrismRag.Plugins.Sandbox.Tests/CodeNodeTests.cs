using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Code;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Sandbox.Tests;

/// <summary>A sandbox that answers with a scripted result and records the requests.</summary>
internal sealed class FakeSandbox : ICodeSandbox
{
    public List<SandboxRequest> Requests { get; } = [];

    public Func<SandboxRequest, SandboxResult> Answer { get; set; } = _ => new SandboxResult(0, string.Empty, string.Empty);

    public SandboxDescriptor Descriptor { get; } = new() { Id = "fake", DisplayName = "Fake", Languages = ["python", "javascript"], Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput };

    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Answer(request));
    }

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy);
}

/// <summary>The operator's sandbox: the fake one, or none.</summary>
internal sealed class FakeAccess(ICodeSandbox? sandbox) : ISandboxAccess
{
    public Task<ICodeSandbox?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(sandbox);
}

/// <summary>The Code node with a fake sandbox (FR-AGT-020, FR-TOOL-022).</summary>
[Trait("Category", "Component")]
public sealed class CodeNodeTests : IDisposable
{
    private static readonly NodeCatalog _catalog = new([new BeginNodeFactory(), new CodeNodeFactory(), new MessageNodeFactory()]);
    private readonly FakeSandbox _sandbox = new();
    private readonly InMemoryBlobStore _blobs = new();
    private readonly ServiceProvider _services;

    public CodeNodeTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISandboxAccess>(new FakeAccess(_sandbox));
        services.AddSingleton<IBlobStore>(_blobs);
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Inputs_are_passed__the_result_and_each_declared_output_are_written__and_a_file_left_becomes_an_attachment()
    {
        _sandbox.Answer = request => new SandboxResult(0, "printed\n", string.Empty)
        {
            Result = """{"total": 12, "label": "ok"}""",
            Files = [new SandboxFile("chart.png", new byte[] { 1, 2, 3 })],
        };
        var canvas = Canvas(Code(new
        {
            language = "python",
            code = "def main(query, count):\n    return {'total': count * 4, 'label': 'ok'}",
            inputs = new { query = "{{sys.query}}", count = 3 },
            outputs = new[] { new { name = "total", type = "number" }, new { name = "label", type = "string" } },
            timeoutSeconds = 5,
        }));

        var events = await RunAsync(canvas, "boats");

        Failures(events).Should().BeEmpty();
        var sent = _sandbox.Requests.Single();
        (sent.Language, sent.Inputs["query"], sent.Inputs["count"], sent.Timeout).Should().Be(("python", "\"boats\"", "3", TimeSpan.FromSeconds(5)));
        var outputs = Outputs(events, "code");
        (outputs.GetProperty("total").GetInt32(), outputs.GetProperty("label").GetString(), outputs.GetProperty("stdout").GetString()).Should().Be((12, "ok", "printed\n"));
        outputs.GetProperty("result").GetProperty("total").GetInt32().Should().Be(12);
        var file = outputs.GetProperty("files").EnumerateArray().Single();
        (file.GetProperty("name").GetString(), file.GetProperty("mediaType").GetString(), file.GetProperty("sizeBytes").GetInt64()).Should().Be(("chart.png", "image/png", 3));
        var attachment = events.OfType<NodeAttachmentEvent>().Single();
        attachment.BlobKey.Should().Be(file.GetProperty("blobKey").GetString());
        await using var stored = await _blobs.OpenReadAsync(BlobKey.Parse(attachment.BlobKey), null, Cancellation);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, Cancellation);
        copy.ToArray().Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Code_that_fails__fails_the_node_for_its_error_policy__and_a_missing_declared_output_too()
    {
        _sandbox.Answer = request => request.Code.Contains("boom", StringComparison.Ordinal)
            ? new SandboxResult(1, string.Empty, "Traceback: boom")
            : request.Code.Contains("slow", StringComparison.Ordinal)
                ? new SandboxResult(137, string.Empty, "[stopped]") { TimedOut = true }
                : new SandboxResult(0, string.Empty, string.Empty) { Result = """{"other": 1}""" };
        var branching = Canvas(
            [Code(new { language = "python", code = "raise boom", onError = new { action = "branch" } }), new { id = "fallback", type = "message", config = new { text = "fell back" } }],
            [new { from = "begin", to = "code" }, new { from = "code", to = "fallback", port = "error" }]);

        var failed = await RunAsync(branching);
        var slow = await RunAsync(Canvas(Code(new { language = "python", code = "slow" })));
        var missing = await RunAsync(Canvas(Code(new { language = "javascript", code = "return", outputs = new[] { new { name = "total" } } })));

        failed.OfType<NodeFailedEvent>().Should().ContainSingle(failure => failure.Code == CodeRuns.FailedCode && failure.Handled && failure.Message.Contains("boom"));
        failed.OfType<NodeCompletedEvent>().Should().Contain(completed => completed.NodeId == "code" && completed.Port == "error");
        Failures(slow).Should().ContainSingle(failure => failure.StartsWith(CodeRuns.FailedCode, StringComparison.Ordinal) && failure.Contains("ran out of time"));
        Failures(missing).Should().ContainSingle(failure => failure.StartsWith(CodeRuns.OutputMissingCode, StringComparison.Ordinal) && failure.Contains("'total'"));
    }

    [Fact]
    public async Task Files_given_to_the_node__are_read_from_the_workspace__and_one_of_another_workspace_is_refused()
    {
        var workspace = WorkspaceId.New();
        var key = BlobKey.Run(workspace, RunId.New(), "upload/data.csv");
        await _blobs.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("a,b\n1,2")), null, Cancellation);
        var foreign = BlobKey.Run(WorkspaceId.New(), RunId.New(), "upload/data.csv");
        _sandbox.Answer = _ => new SandboxResult(0, string.Empty, string.Empty);

        var read = await RunAsync(Canvas(Code(new { language = "python", code = "x", files = new[] { new { name = "data.csv", blobKey = key.ToString() } } })), workspace: workspace);
        var refused = await RunAsync(Canvas(Code(new { language = "python", code = "x", files = new[] { new { name = "data.csv", blobKey = foreign.ToString() } } })), workspace: workspace);

        Failures(read).Should().BeEmpty();
        Encoding.UTF8.GetString(_sandbox.Requests[0].Files.Single().Content.Span).Should().Be("a,b\n1,2");
        Failures(refused).Should().ContainSingle(failure => failure.Contains("not one of this workspace's"));
    }

    [Fact]
    public async Task Without_a_sandbox__the_node_fails_with_guidance__and_its_settings_are_checked()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISandboxAccess>(new FakeAccess(null));
        await using var none = services.BuildServiceProvider();
        var factory = new CodeNodeFactory();
        static NodeDefinition Node(object config) => new("code", "code", JsonSerializer.SerializeToElement(config));
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);

        var events = await RunAsync(Canvas(Code(new { language = "python", code = "print(1)" })), services: none);

        Failures(events).Should().ContainSingle(failure => failure.StartsWith(CodeRuns.UnavailableCode, StringComparison.Ordinal) && failure.Contains("Administration, Sandbox"));
        factory.Descriptor.RequiresSandbox.Should().BeTrue();
        factory.Validate(Node(new { language = "python", code = "x" }), graph).IsValid.Should().BeTrue();
        factory.Validate(Node(new { language = "cobol", code = " " }), graph).Issues.Select(issue => issue.Field).Should().BeEquivalentTo(["language", "code"]);
        factory.Validate(Node(new { language = "python", code = "x", outputs = new[] { new { name = "stdout" }, new { name = "ok" }, new { name = "ok" }, new { name = "1bad" } } }), graph)
            .Issues.Should().HaveCount(3);
    }

    [Fact]
    public async Task The_code_tool__runs_in_the_sandbox__refuses_another_language__and_says_why_without_a_sandbox()
    {
        _sandbox.Answer = _ => new SandboxResult(0, "4\n", string.Empty) { Result = "4" };
        var provider = new CodeExecutionToolProvider();

        var tool = (AIFunction)(await provider.CreateToolsAsync(new Context(_sandbox), Cancellation)).Single();
        var ran = await tool.InvokeAsync(new AIFunctionArguments { ["language"] = "python", ["code"] = "print(2 + 2)" }, Cancellation);
        var other = await tool.InvokeAsync(new AIFunctionArguments { ["language"] = "ruby", ["code"] = "puts 4" }, Cancellation);
        var without = await ((AIFunction)(await provider.CreateToolsAsync(new Context(null), Cancellation)).Single()).InvokeAsync(new AIFunctionArguments { ["language"] = "python", ["code"] = "1" }, Cancellation);

        provider.Describe().Single().RequiresSandbox.Should().BeTrue();
        JsonSerializer.Serialize(ran).Should().Contain("\"stdout\":\"4\\n\"").And.Contain("\"exitCode\":0");
        _sandbox.Requests.Single().Timeout.Should().Be(TimeSpan.FromSeconds(9));
        other!.ToString().Should().Contain("not ruby");
        without!.ToString().Should().Be(CodeRuns.Unavailable);
    }

    public void Dispose() => _services.Dispose();

    private static object Code(object config) => new { id = "code", type = "code", config };

    private static string Canvas(object code) => Canvas([code], [new { from = "begin", to = "code" }]);

    private static string Canvas(object[] nodes, object[] edges) =>
        JsonSerializer.Serialize(new { schemaVersion = "1.0", kind = "agent", nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "conversational" } } }.Concat(nodes), edges });

    private Task<List<WorkflowEvent>> RunAsync(string canvas, string query = "hello", IServiceProvider? services = null, WorkspaceId? workspace = null) =>
        RunAsync(canvas, query, services ?? _services, workspace ?? WorkspaceId.New());

    private static async Task<List<WorkflowEvent>> RunAsync(string canvas, string query, IServiceProvider services, WorkspaceId workspace)
    {
        var compiled = new CanvasCompiler(_catalog).CompileForRun(CanvasSerializer.Deserialize(canvas), workspace, services, new RunActivationContext(RunId.New(), workspace, EnvironmentVariables.Empty));
        var events = new List<WorkflowEvent>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, new AgentRunInput { Query = query }.ToJson(), cancellationToken: Cancellation);
        await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
        {
            events.Add(workflowEvent);
        }

        return events;
    }

    private static JsonElement Outputs(IEnumerable<WorkflowEvent> events, string node) =>
        JsonDocument.Parse(events.OfType<NodeCompletedEvent>().Last(completed => completed.NodeId == node).Outputs ?? "null").RootElement.Clone();

    private static IReadOnlyList<string> Failures(IEnumerable<WorkflowEvent> events) => [.. events.OfType<NodeFailedEvent>().Select(failed => $"{failed.Code}: {failed.Message}")];

    private sealed class Context(ICodeSandbox? sandbox) : ToolActivationContext
    {
        public override WorkspaceId Workspace { get; } = WorkspaceId.New();

        public override RunId? Run => null;

        public override UserId? User => null;

        public override JsonElement? Settings { get; } = JsonSerializer.SerializeToElement(new { timeoutSeconds = 9 });

        public override HttpClient HttpClient => throw new NotSupportedException();

        public override ICodeSandbox? Sandbox => sandbox;

        public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    }
}
