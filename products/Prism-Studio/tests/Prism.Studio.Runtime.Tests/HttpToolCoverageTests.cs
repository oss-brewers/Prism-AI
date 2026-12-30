using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tools;
using Prism.Studio.Extensions;
using Prism.Studio.Runtime.Tools;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T2.3: the http source's settings and bindings at their edges: settings that are not text, a body with nulls and missing arguments, a
/// placeholder inside a longer text, a call outside a run, a status that is neither success nor client error, an answer whose body stalls, and a test
/// whose answer is longer than a report keeps.</summary>
[Trait("Category", "Unit")]
public sealed class HttpToolCoverageTests(NodeHttpStub stub) : IClassFixture<NodeHttpStub>
{
    private static readonly object Empty = new { type = "object" };

    private string Url(string path) => new Uri(stub.Address, path).ToString();

    private static object Parameters(params string[] names) => new { type = "object", properties = names.ToDictionary(n => n, _ => (object)new { type = "string" }) };

    [Fact]
    public async Task Settings_that_are_not_text_are_sent_as_their_json_and_a_placeholder_inside_a_text_takes_nothing_when_missing()
    {
        var tool = Http.Tool(new
        {
            method = "GET",
            url = Url("/echo"),
            query = new Dictionary<string, object> { ["limit"] = 5, ["who"] = "{who}" },
            headers = new Dictionary<string, string> { ["X-Region"] = "eu-{region}" },
        }, parameters: Parameters("who", "region"));

        var answer = await Http.CallAsync(tool, new { who = new { name = "ann" } });

        answer.GetProperty("query").GetProperty("limit").GetString().Should().Be("5");
        answer.GetProperty("query").GetProperty("who").GetString().Should().Be("""{"name":"ann"}""");
        answer.GetProperty("region").GetString().Should().Be("eu-");
    }

    [Fact]
    public async Task A_body_keeps_its_nulls_drops_a_missing_argument_in_a_list_to_empty_and_takes_a_null_argument_as_null()
    {
        var tool = Http.Tool(new
        {
            method = "POST",
            url = Url("/echo"),
            body = new { kept = (string?)null, list = new[] { null, "{note}", "fixed" }, id = "{id}" },
        }, risk: "StateChanging", parameters: Parameters("note", "id"));

        var answer = await Http.CallAsync(tool, new { id = (string?)null }, Http.Activation(run: "run_null"));
        var body = JsonElement.Parse(answer.GetProperty("body").GetString()!);

        body.GetProperty("kept").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("list")[0].ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("list")[1].GetString().Should().BeEmpty();
        body.GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null);

        var whole = Http.Tool(new { method = "POST", url = Url("/echo"), body = "{id}" }, risk: "StateChanging", parameters: Parameters("id"));
        (await Http.CallAsync(whole, new { id = (string?)null })).GetProperty("body").GetString().Should().Be("null", "a body that fills to nothing is sent as null");
    }

    [Fact]
    public async Task A_call_outside_a_run_still_carries_an_idempotency_key()
    {
        var activation = new Prism.Studio.Extensions.ToolActivation(new WorkspaceId("acme"), new ServiceCollection().BuildServiceProvider());
        var tool = Http.Tool(new { method = "POST", url = Url("/echo") }, risk: "Destructive", parameters: Empty);

        var answer = await Http.CallAsync(tool, new { }, activation);

        answer.GetProperty("idempotency").GetString().Should().HaveLength(32);
    }

    [Fact]
    public async Task A_host_the_workspaces_policy_does_not_allow_is_refused_before_anything_is_sent()
    {
        var asked = new List<(WorkspaceId Workspace, string Host)>();
        ToolActivation Activation(bool allows) => new(new WorkspaceId("acme"),
            new ServiceCollection().AddSingleton<Prism.Studio.Runtime.Flows.IFlowHostPolicy>(new RecordingHosts(asked, allows)).BuildServiceProvider());
        var tool = Http.Tool(new { method = "GET", url = Url("/echo"), query = new Dictionary<string, object> { ["who"] = "{who}" } }, parameters: Parameters("who"));

        var refused = await FluentActions.Awaiting(() => Http.CallAsync(tool, new { who = "ann" }, Activation(allows: false))).Should().ThrowAsync<ToolException>();

        refused.Which.Code.Should().Be("http.blocked", "a host the policy refuses is answered as an address the outbound guard blocks");
        refused.Which.Message.Should().Contain(stub.Address.Host);
        asked.Should().Equal((new WorkspaceId("acme"), stub.Address.Host));

        // The same call where the policy allows the host goes through; and a host that answers no policy question is asked nothing.
        (await Http.CallAsync(tool, new { who = "ann" }, Activation(allows: true))).GetProperty("query").GetProperty("who").GetString().Should().Be("ann");
        (await Http.CallAsync(tool, new { who = "ann" })).GetProperty("query").GetProperty("who").GetString().Should().Be("ann");
    }

    private sealed class RecordingHosts(List<(WorkspaceId Workspace, string Host)> asked, bool allows) : Prism.Studio.Runtime.Flows.IFlowHostPolicy
    {
        public ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct)
        {
            asked.Add((workspace, host));
            return ValueTask.FromResult(allows);
        }
    }

    [Fact]
    public async Task A_status_that_is_neither_success_nor_a_client_error_is_transient_and_a_body_that_stalls_times_out()
    {
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/status/{code}") }, parameters: Parameters("code")), new { code = "302" }))
            .Should().ThrowAsync<ToolTransientException>()).Which.Code.Should().Be("http.302");
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/stall") }, parameters: Empty, timeoutSeconds: 1), new { }))
            .Should().ThrowAsync<ToolTransientException>()).Which.Code.Should().Be("http.timeout");
    }

    [Fact]
    public async Task Settings_without_a_method_are_refused_and_a_test_reports_at_most_2000_characters_of_a_long_answer()
    {
        var source = new HttpToolSource(Http.Clients);
        await FluentActions.Awaiting(async () => await source.CreateAsync(Http.Tool(new { url = Url("/echo") }, parameters: Empty), Http.Activation(), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().WithMessage("*needs a method*");

        var test = await source.TestAsync(Http.Tool(new { method = "GET", url = Url("/status/{code}"), testArguments = new { code = "200" } }, parameters: Parameters("code")),
            Http.Activation(), CancellationToken.None);

        test.Succeeded.Should().BeTrue();
        test.Message.Length.Should().Be(HttpToolSource.MaxReportedBody);
        var function = await source.CreateAsync(Http.Tool(new { method = "GET", url = Url("/echo") }, parameters: Empty), Http.Activation(), CancellationToken.None);
        (await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["ignored"] = null }), CancellationToken.None)).Should().NotBeNull();
    }
}
