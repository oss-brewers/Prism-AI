using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Canvas;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Code;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Sandbox.Tests;

/// <summary>The remote sandbox's settings, failures and health against the fake executor.</summary>
[Trait("Category", "Component")]
public sealed class RemoteSandboxEdgeTests(RemoteSandboxFixture fixture) : IClassFixture<RemoteSandboxFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_request_settings_override_the_address_token_and_time__and_an_input_that_is_not_JSON_goes_as_text()
    {
        var unset = fixture.Create(null, null);
        var request = new SandboxRequest("script", "inputs")
        {
            Inputs = new Dictionary<string, string> { ["word"] = "plain text", ["n"] = "2" },
            Settings = new Dictionary<string, string> { ["url"] = fixture.Executor.Address.ToString().TrimEnd('/'), ["token"] = FakeExecutor.Token, ["timeoutSeconds"] = "7" },
        };

        var result = await unset.ExecuteAsync(request, Cancellation);

        result.StandardOutput.Should().Be("""{"word":"plain text","n":2}|7000""");
    }

    [Fact]
    public async Task No_address__a_refusal__a_wrong_token__a_failure_and_an_unreachable_executor__are_port_errors()
    {
        await FluentActions.Awaiting(() => fixture.Create(null, null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>().WithMessage("*no executor address*");
        await FluentActions.Awaiting(() => fixture.Create(new Uri("ftp://example.org/"), null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => fixture.Create(fixture.Executor.Address, "wrong").ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>().WithMessage("*401*");
        await FluentActions.Awaiting(() => fixture.Create(new Uri("http://127.0.0.1:1/"), null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<TransientPortException>();
        fixture.Executor.Refuse = 503;
        try
        {
            await FluentActions.Awaiting(() => fixture.Remote.ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<TransientPortException>().WithMessage("*503*refused on purpose*");
            fixture.Executor.Refuse = 422;
            await FluentActions.Awaiting(() => fixture.Remote.ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        }
        finally
        {
            fixture.Executor.Refuse = null;
        }
    }

    [Fact]
    public async Task Health__is_unhealthy_without_an_address__with_a_wrong_token__and_when_the_executor_cannot_be_reached()
    {
        (await fixture.Create(null, null).CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Unhealthy);
        (await fixture.Create(fixture.Executor.Address, "wrong").CheckHealthAsync(Cancellation)).Description.Should().Contain("401");
        (await fixture.Create(new Uri("http://127.0.0.1:1"), null).CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Unhealthy);
        (await fixture.Create(new Uri(fixture.Executor.Address.ToString().TrimEnd('/')), FakeExecutor.Token).CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Healthy);
    }
}

/// <summary>The Code plugin's helpers and the node's edges.</summary>
[Trait("Category", "Unit")]
public sealed class CodeRunsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("notes.txt", "text/plain")]
    [InlineData("run.LOG", "text/plain")]
    [InlineData("table.csv", "text/csv")]
    [InlineData("data.json", "application/json")]
    [InlineData("page.html", "text/html")]
    [InlineData("page.htm", "text/html")]
    [InlineData("readme.md", "text/markdown")]
    [InlineData("chart.png", "image/png")]
    [InlineData("photo.jpg", "image/jpeg")]
    [InlineData("photo.JPEG", "image/jpeg")]
    [InlineData("anim.gif", "image/gif")]
    [InlineData("logo.svg", "image/svg+xml")]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("sheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("blob.bin", "application/octet-stream")]
    [InlineData("noextension", "application/octet-stream")]
    public void A_files_media_type__is_known_by_its_extension(string name, string mediaType) => CodeRuns.MediaType(name).Should().Be(mediaType);

    [Fact]
    public void A_long_text__is_cut_to_its_end__and_names_are_checked()
    {
        CodeRuns.Tail(new string('a', 2000) + "end").Should().StartWith("…").And.EndWith("end").And.HaveLength(1001);
        CodeRuns.Tail(" short ").Should().Be("short");
        (CodeRuns.IsName("total_2"), CodeRuns.IsName("2total"), CodeRuns.IsName("with space")).Should().Be((true, false, false));
    }

    [Fact]
    public async Task A_host_without_sandbox_access_or_blob_store__fails_the_node__and_a_result_that_is_not_an_object_lacks_its_outputs()
    {
        var sandbox = new FakeSandbox { Answer = _ => new SandboxResult(0, string.Empty, string.Empty) { Result = "[1, 2]" } };
        var bare = new ServiceCollection().BuildServiceProvider();
        var withSandbox = new ServiceCollection().AddSingleton<ISandboxAccess>(new FakeAccess(sandbox)).BuildServiceProvider();

        var noAccess = await RunAsync(new { language = "python", code = "x" }, bare);
        var noBlobs = await RunAsync(new { language = "python", code = "x", files = new[] { new { blobKey = "ws/x/run/y/file.txt" } } }, withSandbox);
        var notObject = await RunAsync(new { language = "python", code = "x", outputs = new[] { new { name = "total" } } }, withSandbox);
        var unnamedFiles = await RunAsync(new { language = "python", code = "x" }, new ServiceCollection().AddSingleton<ISandboxAccess>(new FakeAccess(new FakeSandbox
        {
            Answer = _ => new SandboxResult(0, string.Empty, string.Empty) { Files = [new SandboxFile("left.txt", new byte[] { 1 })] },
        })).BuildServiceProvider());

        Failures(noAccess).Should().ContainSingle(failure => failure.StartsWith(CodeRuns.UnavailableCode, StringComparison.Ordinal));
        Failures(noBlobs).Should().ContainSingle(failure => failure.Contains("no blob store"));
        Failures(notObject).Should().ContainSingle(failure => failure.StartsWith(CodeRuns.OutputMissingCode, StringComparison.Ordinal));
        Failures(unnamedFiles).Should().BeEmpty();
        JsonDocument.Parse(unnamedFiles.OfType<NodeCompletedEvent>().Last(completed => completed.NodeId == "code").Outputs!).RootElement.GetProperty("files")[0].GetProperty("name").GetString().Should().Be("left.txt");
        sandbox.Requests.Should().ContainSingle().Which.Timeout.Should().BeNull("the node gives no time limit, so the sandbox's own holds");
    }

    [Fact]
    public async Task The_code_tool_without_settings__leaves_the_time_limit_to_the_sandbox()
    {
        var sandbox = new FakeSandbox();
        var tool = (AIFunction)(await new CodeExecutionToolProvider().CreateToolsAsync(new BareContext(sandbox), Cancellation)).Single();

        await tool.InvokeAsync(new AIFunctionArguments { ["language"] = "javascript", ["code"] = "1" }, Cancellation);

        sandbox.Requests.Single().Timeout.Should().BeNull();
    }

    private static async Task<List<WorkflowEvent>> RunAsync(object config, IServiceProvider services)
    {
        var catalog = new NodeCatalog([new BeginNodeFactory(), new CodeNodeFactory()]);
        var canvas = JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            kind = "agent",
            nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "conversational" } }, new { id = "code", type = "code", config } },
            edges = new[] { new { from = "begin", to = "code" } },
        });
        var workspace = WorkspaceId.New();
        var compiled = new CanvasCompiler(catalog).CompileForRun(CanvasSerializer.Deserialize(canvas), workspace, services, new RunActivationContext(RunId.New(), workspace, EnvironmentVariables.Empty));
        var events = new List<WorkflowEvent>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, new AgentRunInput { Query = "q" }.ToJson(), cancellationToken: Cancellation);
        await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
        {
            events.Add(workflowEvent);
        }

        return events;
    }

    private static IReadOnlyList<string> Failures(IEnumerable<WorkflowEvent> events) => [.. events.OfType<NodeFailedEvent>().Select(failed => $"{failed.Code}: {failed.Message}")];

    private sealed class BareContext(ICodeSandbox sandbox) : ToolActivationContext
    {
        public override WorkspaceId Workspace { get; } = WorkspaceId.New();

        public override RunId? Run => null;

        public override UserId? User => null;

        public override JsonElement? Settings => null;

        public override HttpClient HttpClient => throw new NotSupportedException();

        public override ICodeSandbox? Sandbox => sandbox;

        public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    }
}
