using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Prism.Agents.Sandbox;
using Prism.Gateway;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Runtime.Flows;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.5: a flow's model call through the gateway: its messages, its structured answer, its usage, and a refusal or an answer that is not
/// JSON as the node's failure.</summary>
[Trait("Category", "Unit")]
public sealed class GatewayNodeModelsTests
{
    private static readonly NodeCall Call = new(null, Plans.Acme, "ask", 2, "run_m/ask/2/0");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (GatewayNodeModels Models, IModelGateway Gateway, IChatClient Client) Models(ChatResponse? response = null)
    {
        var client = Substitute.For<IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>()).Returns(response ?? new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        var gateway = Substitute.For<IModelGateway>();
        gateway.GetChatClientAsync(Arg.Any<ModelRequest>(), Arg.Any<CancellationToken>()).Returns(client);
        return (new GatewayNodeModels(gateway), gateway, client);
    }

    [Fact]
    public async Task Instructions_go_first_a_schema_asks_for_json_and_the_answer_is_read_with_its_usage()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"city":"Paris"}""")) { Usage = new UsageDetails { InputTokenCount = 7, OutputTokenCount = 3 } };
        var (models, gateway, client) = Models(response);
        var longKey = new string('k', ModelCallTags.MaxValueLength + 20);

        var answer = await models.CompleteAsync(Call with { IdempotencyKey = longKey }, new ModelPrompt("route:fast", "Be brief.", "Capital of France?")
        {
            OutputSchema = JsonElement.Parse("""{"type":"object"}"""),
        }, Ct);

        answer.Structured!.Value.GetProperty("city").GetString().Should().Be("Paris");
        (answer.Usage.InputTokens, answer.Usage.OutputTokens).Should().Be((7L, 3L));
        await gateway.Received(1).GetChatClientAsync(Arg.Is<ModelRequest>(r => r.Tenant == "acme" && r.Target == new ModelTarget.Route("fast")
            && r.Use.Tags.Extra!["call"].Length == ModelCallTags.MaxValueLength && r.Use.Tags.RunId == null), Arg.Any<CancellationToken>());
        await client.Received(1).GetResponseAsync(Arg.Is<IEnumerable<ChatMessage>>(m => m.Count() == 2 && m.First().Role == ChatRole.System),
            Arg.Is<ChatOptions?>(o => o != null && o.ResponseFormat is ChatResponseFormatJson), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Without_instructions_or_a_schema_the_prompt_goes_alone_and_the_text_is_the_answer()
    {
        var (models, _, client) = Models(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Paris.")) { Usage = new UsageDetails() });

        var empty = await models.CompleteAsync(Call, new ModelPrompt(null, string.Empty, "Capital?"), Ct);
        var none = await models.CompleteAsync(Call, new ModelPrompt(null, null, "Capital?"), Ct);

        (empty.Text, empty.Structured, empty.Usage.InputTokens).Should().Be(("Paris.", (JsonElement?)null, 0L));
        none.Text.Should().Be("Paris.");
        await client.Received(2).GetResponseAsync(Arg.Is<IEnumerable<ChatMessage>>(m => m.Count() == 1), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_refusal_of_the_gateway_and_an_answer_that_is_not_json_are_the_nodes_failures()
    {
        var gateway = Substitute.For<IModelGateway>();
        gateway.GetChatClientAsync(Arg.Any<ModelRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new GatewayConfigurationException("No model is configured."));
        var refused = await FluentActions.Awaiting(() => new GatewayNodeModels(gateway).CompleteAsync(Call, new ModelPrompt("default", null, "x"), Ct).AsTask())
            .Should().ThrowAsync<NodeFailedException>();
        refused.Which.Code.Should().Be(GatewayNodeModels.RefusedCode);

        var (models, _, _) = Models(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Paris, of course.")));
        var notJson = await FluentActions.Awaiting(() => models.CompleteAsync(Call, new ModelPrompt(null, null, "x") { OutputSchema = JsonElement.Parse("{}") }, Ct).AsTask())
            .Should().ThrowAsync<NodeFailedException>();
        notJson.Which.Code.Should().Be(RunLimits.NodeFailedCode);
        await FluentActions.Awaiting(() => models.CompleteAsync(null!, new ModelPrompt(null, null, "x"), Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => models.CompleteAsync(Call, null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }
}

/// <summary>A service on 127.0.0.1 for a flow's HTTP node and the http tools: it echoes what it was sent, answers a body larger than the node keeps,
/// an empty answer, a status on demand, a slow answer and one whose body stalls.</summary>
public sealed class NodeHttpStub : IAsyncLifetime
{
    private WebApplication? _app;

    public Uri Address { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.MapMethods("/echo", ["GET", "POST", "PUT"], async (HttpContext http) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync();
            http.Response.Headers["X-Seen"] = http.Request.Headers.Authorization.ToString();
            return Results.Json(new
            {
                method = http.Request.Method,
                contentType = http.Request.ContentType,
                idempotency = http.Request.Headers["Idempotency-Key"].ToString(),
                trace = http.Request.Headers["X-Trace"].ToString(),
                region = http.Request.Headers["X-Region"].ToString(),
                query = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()),
                authorization = http.Request.Headers.Authorization.ToString(),
                body,
            });
        });
        _app.MapGet("/big", () => Results.Text(new string('x', GuardedNodeHttp.MaximumBody + 10)));
        _app.MapGet("/empty", () => Results.StatusCode(204));
        _app.MapGet("/status/{code:int}", (int code) => Results.Text(new string('x', 3000), statusCode: code));
        _app.MapGet("/stall", async (HttpContext http, CancellationToken ct) =>
        {
            // The headers and a part of the body go at once; the rest never comes.
            http.Response.ContentType = "text/plain";
            await http.Response.WriteAsync("partial", ct);
            await http.Response.Body.FlushAsync(ct);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        });
        _app.MapGet("/slow", async (CancellationToken ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return Results.Ok();
        });
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>T7.5: a flow's HTTP node: what is not an http address is refused, a safe method sends no body and no key, the content type is the
/// node's, the credential is a bearer token kept out of the answer, a long answer is cut, and a failure to reach the host or a slow answer is
/// transient.</summary>
[Trait("Category", "Unit")]
public sealed class GuardedNodeHttpTests(NodeHttpStub stub) : IClassFixture<NodeHttpStub>
{
    private const string Secret = "node-http-s3cr3t";

    private static readonly NodeCall Call = new(null, Plans.Acme, "post", 2, "run_h/post/2/0");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Url(string path) => new Uri(stub.Address, path).ToString();

    private static GuardedNodeHttp Http(params string[] allowed) => new(Tests.Http.Guarded(allowed.Length == 0 ? ["127.0.0.1"] : allowed), new AnyHostPolicy(), new FixedSecrets());

    private static HttpCall Request(string method, string url, string? body = null, Dictionary<string, string>? headers = null, string? credential = null, TimeSpan? timeout = null) =>
        new(method, url, headers ?? [], body, credential, timeout ?? TimeSpan.FromSeconds(5));

    [Theory]
    [InlineData("not an address")]
    [InlineData("ftp://127.0.0.1/file")]
    [InlineData("/relative")]
    public async Task What_is_not_an_http_address_is_refused(string url) =>
        (await FluentActions.Awaiting(() => Http().SendAsync(Call, Request("GET", url), Ct).AsTask()).Should().ThrowAsync<NodeFailedException>())
            .Which.Code.Should().Be(RunLimits.InputFailedCode);

    [Fact]
    public async Task A_post_carries_its_content_type_its_headers_the_key_and_the_credential_kept_out_of_the_answer()
    {
        var answer = await Http().SendAsync(Call, Request("POST", Url("/echo"), "amount=12",
            new Dictionary<string, string> { ["Content-Type"] = "text/plain; charset=utf-8", ["X-Trace"] = "t-1", ["Idempotency-Key"] = "theirs" }, credential: "orders"), Ct);

        answer.Status.Should().Be(200);
        answer.MediaType.Should().Be("application/json");
        var echoed = JsonElement.Parse(answer.Body);
        echoed.GetProperty("contentType").GetString().Should().StartWith("text/plain");
        echoed.GetProperty("trace").GetString().Should().Be("t-1");
        echoed.GetProperty("idempotency").GetString().Should().Be("run_h/post/2/0", "the call's key takes the place of one the node set");
        echoed.GetProperty("authorization").GetString().Should().Be("Bearer [redacted]");
        echoed.GetProperty("body").GetString().Should().Be("amount=12");
        answer.Headers["X-Seen"].Should().Be("Bearer [redacted]");
        answer.Body.Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_put_without_a_content_type_sends_json_and_without_a_credential_no_authorisation()
    {
        var answer = await Http().SendAsync(Call, Request("PUT", Url("/echo"), """{"a":1}""", credential: string.Empty), Ct);

        var echoed = JsonElement.Parse(answer.Body);
        echoed.GetProperty("contentType").GetString().Should().StartWith("application/json");
        echoed.GetProperty("authorization").GetString().Should().BeEmpty();
        echoed.GetProperty("idempotency").GetString().Should().Be("run_h/post/2/0");
    }

    [Fact]
    public async Task A_safe_method_sends_no_body_and_no_key()
    {
        var answer = await Http().SendAsync(Call, Request("GET", Url("/echo"), "ignored"), Ct);

        var echoed = JsonElement.Parse(answer.Body);
        (echoed.GetProperty("body").GetString(), echoed.GetProperty("idempotency").GetString()).Should().Be((string.Empty, string.Empty));
    }

    [Fact]
    public async Task A_long_answer_is_cut_and_an_empty_one_has_no_media_type()
    {
        (await Http().SendAsync(Call, Request("GET", Url("/big")), Ct)).Body.Length.Should().Be(GuardedNodeHttp.MaximumBody);
        var empty = await Http().SendAsync(Call, Request("GET", Url("/empty")), Ct);
        (empty.Status, empty.Body, empty.MediaType).Should().Be((204, string.Empty, (string?)null));
    }

    [Fact]
    public async Task A_host_the_guard_blocks_and_a_slow_answer_are_transient()
    {
        await FluentActions.Awaiting(() => new GuardedNodeHttp(Tests.Http.Guarded(), new AnyHostPolicy(), new FixedSecrets()).SendAsync(Call, Request("GET", Url("/echo")), Ct).AsTask())
            .Should().ThrowAsync<TransientPortException>().WithMessage("*failed*");
        await FluentActions.Awaiting(() => Http().SendAsync(Call, Request("GET", Url("/slow"), timeout: TimeSpan.FromMilliseconds(200)), Ct).AsTask())
            .Should().ThrowAsync<TransientPortException>().WithMessage("*took longer*");
        await FluentActions.Awaiting(() => Http().SendAsync(null!, Request("GET", Url("/echo")), Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => Http().SendAsync(Call, null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }

    private sealed class FixedSecrets : Secrets.ISecretReader
    {
        public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct) => ValueTask.FromResult(Secret);
    }
}

/// <summary>T7.5: code that runs too long is the node's failure; inputs that are not an object are none; a program without a result gives its output.</summary>
[Trait("Category", "Unit")]
public sealed class CodeNodeCoverageTests
{
    private static readonly NodeCall Call = new(null, Plans.Acme, "calc", 2, "run_c/calc/2/0");

    private static AgentsNodeSandbox Sandbox(SandboxExecution execution, out ISandbox sandbox)
    {
        sandbox = Substitute.For<ISandbox>();
        sandbox.ExecuteAsync(Arg.Any<SandboxRequest>(), Arg.Any<CancellationToken>()).Returns(execution);
        var provider = Substitute.For<ISandboxProvider>();
        provider.AcquireAsync(Arg.Any<SandboxSpec>(), Arg.Any<CancellationToken>()).Returns(sandbox);
        return new AgentsNodeSandbox(new ServiceCollection().AddSingleton(provider).BuildServiceProvider(), TimeProvider.System);
    }

    [Fact]
    public async Task A_program_without_a_result_gives_its_output_and_inputs_that_are_not_an_object_are_none()
    {
        var nodes = Sandbox(new SandboxExecution(0, "printed", string.Empty, null, TimeSpan.FromSeconds(1), false, false), out var sandbox);

        var answer = await nodes.RunAsync(Call, new CodeCall("python", "print('printed')", JsonElement.Parse("[1]"), JsonElement.Parse("""{"isolation":"none-such"}"""), TimeSpan.FromSeconds(3)),
            CancellationToken.None);

        answer.Result.GetString().Should().Be("printed");
        await sandbox.Received(1).ExecuteAsync(Arg.Is<SandboxRequest>(r => r.Inputs.Count == 0), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_program_that_runs_too_long_is_the_nodes_failure()
    {
        var nodes = Sandbox(new SandboxExecution(0, string.Empty, string.Empty, null, TimeSpan.FromSeconds(3), true, false), out _);

        await FluentActions.Awaiting(() => nodes.RunAsync(Call, new CodeCall("python", "while True: pass", JsonElement.Parse("{}"), JsonElement.Parse("""{"isolation":3}"""),
                TimeSpan.FromSeconds(3)), CancellationToken.None).AsTask())
            .Should().ThrowAsync<NodeFailedException>().Where(e => e.Code == AgentsNodeSandbox.FailedCode && e.Message.Contains("longer than"));
        await FluentActions.Awaiting(() => nodes.RunAsync(null!, new CodeCall("python", "x", default, null, TimeSpan.FromSeconds(1)), CancellationToken.None).AsTask())
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => nodes.RunAsync(Call, null!, CancellationToken.None).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }
}
