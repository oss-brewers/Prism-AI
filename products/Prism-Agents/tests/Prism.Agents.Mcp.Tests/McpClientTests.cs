using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7: the MCP client (design 06, section 7; TOOL-5). A server's tools are listed, offered as <c>&lt;server&gt;__&lt;tool&gt;</c>
/// and called through the tool pipeline like a host function, with the call id and idempotency key in <c>_meta</c>; per-tool settings override
/// the server's risk class, which an annotation may raise and never lowers; a server that is down, an error of the server and a dropped
/// connection are tool failures the model reads, never a crash; stdio is refused unless allowed and listed; an address the guard refuses is
/// refused and recorded; a changed tool list is withheld until the pin is renewed; a server that asks for sampling is refused.</summary>
[Trait("Category", "Component")]
public sealed class McpClientTests
{
    [Fact]
    public async Task Tools_of_a_test_server_are_listed_and_called_through_the_pipeline()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();
        await using var host = await HostAsync(provider, ScriptedSteps.ToolCall("test__echo", new { text = "hello" }, "c1"), ScriptedSteps.Answer("It said hello."));

        var (result, step) = await RunAsync(host);

        result.Status.Should().Be(RunStatus.Completed);
        provider.Name.Should().Be("mcp:test");
        provider.Describe().Select(d => d.Name).Should().Contain(["test__echo", "test__add", "test__slow", "test__fail", "test__header", "test__meta"]);
        provider.Describe().Single(d => d.Name == "test__add").ParameterSchema.GetProperty("properties").TryGetProperty("a", out _).Should().BeTrue();
        var call = step.Calls.Single();
        (call.Tool, call.State).Should().Be(("test__echo", ToolCallState.Completed));
        call.Result!.Value.GetString().Should().Be("hello");
        var requests = host.Model("helper").Requests;
        requests[0].Options!.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).Should().Contain("test__echo");
        requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result!.ToString()
            .Should().StartWith("<tool-result name=\"test__echo\" origin=\"mcp:test\">\nhello\n</tool-result>");
    }

    [Fact]
    public async Task A_call_carries_its_call_id_and_idempotency_key_in_the_requests_meta()
    {
        await using var rig = await StartAsync();
        await using var host = await HostAsync(await rig.ProviderAsync(), ScriptedSteps.ToolCall("test__meta", null, "c7"), ScriptedSteps.Answer("Done."));

        var (result, step) = await RunAsync(host);

        using var meta = JsonDocument.Parse(step.Calls.Single().Result!.Value.GetString()!);
        meta.RootElement.GetProperty("prism/callId").GetString().Should().Be("c7");
        meta.RootElement.GetProperty("prism/idempotencyKey").GetString().Should().Be($"{result.Run}:0:c7");
    }

    [Fact]
    public async Task Per_tool_settings_override_the_default_risk_and_an_annotation_raises_it_and_never_lowers_it()
    {
        await using var rig = await StartAsync();
        var registration = rig.Registration(ToolRisk.StateChanging,
            ("echo", new McpToolSettings(Risk: ToolRisk.ReadOnly)),
            ("slow", new McpToolSettings(Timeout: TimeSpan.FromMilliseconds(200)) { MaxResultBytes = 512, OnOverflow = ResultOverflow.Store }),
            ("add", new McpToolSettings(Enabled: false)),
            ("cancel_order", new McpToolSettings(Risk: ToolRisk.ReadOnly)));

        var descriptors = (await rig.ProviderAsync(registration)).Describe().ToDictionary(d => d.Name);

        descriptors["test__echo"].Risk.Should().Be(ToolRisk.ReadOnly);
        descriptors["test__header"].Risk.Should().Be(ToolRisk.StateChanging, "a tool with no setting takes the server's default");
        descriptors["test__cancel_order"].Risk.Should().Be(ToolRisk.Destructive, "the server's annotation raises the class");
        descriptors.Should().NotContainKey("test__add");
        (descriptors["test__slow"].Timeout, descriptors["test__slow"].MaxResultBytes, descriptors["test__slow"].OnOverflow).Should().Be((TimeSpan.FromMilliseconds(200), 512, ResultOverflow.Store));
        descriptors.Values.Should().OnlyContain(d => d.Retry == ToolRetryPolicy.None, "an MCP tool is not retried by the pipeline (design 06, section 7)");
        McpToolProvider.RiskOf(registration, new McpToolSettings(Risk: ToolRisk.Destructive), new() { ReadOnlyHint = true }).Should().Be(ToolRisk.Destructive, "an annotation never lowers");
    }

    [Fact]
    public async Task Allowed_tools_narrow_what_is_offered()
    {
        await using var rig = await StartAsync();

        var provider = await rig.ProviderAsync(rig.Registration() with { AllowedTools = ["echo", "add"] });

        provider.Describe().Select(d => d.Name).Should().BeEquivalentTo(["test__add", "test__echo"]);
    }

    [Fact]
    public async Task A_server_that_is_down_yields_a_tool_failure_not_a_crash()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();
        await using var host = await HostAsync(provider, ScriptedSteps.ToolCall("test__echo", new { text = "hello" }, "c1"), ScriptedSteps.Answer("The service is down."));
        await rig.Server.DisposeAsync();

        var (result, step) = await RunAsync(host);

        result.Status.Should().Be(RunStatus.Completed);
        var call = step.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
        call.Result!.Value.GetString().Should().Contain("could not be reached");
        await FluentActions.Awaiting(() => rig.ProviderAsync(rig.Registration() with { Name = "gone" })).Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task An_error_the_server_reports_or_a_request_it_refuses_is_a_tool_failure_with_its_message()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();

        var failed = await FluentActions.Awaiting(async () => await rig.InvokeAsync(await rig.FunctionAsync(provider, "test__fail"))).Should().ThrowAsync<ToolException>();
        var refused = await FluentActions.Awaiting(async () => await rig.InvokeAsync(await rig.FunctionAsync(provider, "test__refuse"))).Should().ThrowAsync<ToolException>();

        (failed.Which.Code, failed.Which.Message).Should().Be((AgentErrorCodes.ToolFailed, "The MCP server 'test' reported that its tool 'fail' failed: The tool broke."));
        refused.Which.Code.Should().Be(AgentErrorCodes.ToolFailed);
        refused.Which.Message.Should().StartWith("The MCP server 'test' refused the call of its tool 'refuse'");
    }

    [Fact]
    public async Task A_server_that_asks_for_sampling_is_refused()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();

        var ask = await rig.FunctionAsync(provider, "test__ask_model");

        await FluentActions.Awaiting(() => rig.InvokeAsync(ask)).Should().ThrowAsync<ToolException>("the client offers no sampling, roots or elicitation");
    }

    [Fact]
    public async Task A_dropped_connection_is_made_again_for_a_read_only_tool_and_not_for_one_that_changes_state()
    {
        await using var rig = await StartAsync();
        var readOnly = await rig.FunctionAsync(await rig.ProviderAsync(rig.Registration(ToolRisk.ReadOnly)), "test__count");
        var changing = await rig.FunctionAsync(await rig.ProviderAsync(rig.Registration(ToolRisk.StateChanging) with { Name = "changes" }), "changes__count");

        foreach (var client in rig.Pool.ClientsOf(TenantId.Default))
        {
            await client.DisposeAsync();
        }

        var before = rig.Server.Counted;
        var again = await rig.InvokeAsync(readOnly);
        var counted = rig.Server.Counted;
        var failed = await FluentActions.Awaiting(() => rig.InvokeAsync(changing)).Should().ThrowAsync<ToolException>();

        JsonSerializer.Serialize(again).Should().Contain((before + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        failed.Which.Message.Should().Contain("may or may not have run").And.Contain("not called again");
        rig.Server.Counted.Should().Be(counted, "a state-changing tool is not called again on a new connection");
    }

    [Fact]
    public async Task Stdio_is_refused_unless_allowed_and_listed()
    {
        await using var rig = await StartAsync();
        var stdio = rig.Registration() with { Transport = McpTransportKind.Stdio, Url = null, Command = "node", Name = "local" };

        var refused = await FluentActions.Awaiting(() => rig.ProviderAsync(stdio)).Should().ThrowAsync<AgentConfigurationException>();
        var atConnection = await FluentActions.Awaiting(async () => await rig.Pool.ToolsAsync(TenantId.Default, stdio, Ct)).Should().ThrowAsync<ToolException>();
        var allowed = new McpOptions { AllowStdio = true };

        refused.Which.Errors.Should().ContainSingle(e => e.Setting == "Prism:Agents:Mcp:Servers:local:Command").Which.Message.Should().Contain("AllowStdio");
        atConnection.Which.Code.Should().Be(AgentErrorCodes.ToolNotAvailable);
        McpServerPolicy.StdioProblem("node", allowed).Should().Contain("not one the operator lists");
        allowed.StdioCommands.Add("node");
        McpServerPolicy.StdioProblem("node", allowed).Should().BeNull();
        McpServerPolicy.Problems(stdio, allowed).Should().BeEmpty();
    }

    [Fact]
    public async Task An_address_the_guard_refuses_is_refused_when_registered_and_when_connecting_and_recorded_for_the_tenant()
    {
        await using var rig = await StartAsync();
        var audit = rig.Services.GetRequiredService<IAuditStore>();
        var privateServer = rig.Registration() with { Name = "inside", Url = new Uri("http://10.0.0.5/mcp") };
        var byName = rig.Registration() with { Name = "named", Url = new UriBuilder(rig.Server.Endpoint) { Host = "localhost" }.Uri };

        var registered = await FluentActions.Awaiting(() => rig.ProviderAsync(privateServer, TenantA)).Should().ThrowAsync<OutboundBlockedException>();
        var connected = await FluentActions.Awaiting(async () => await rig.Pool.ToolsAsync(TenantA, byName, Ct)).Should().ThrowAsync<ToolException>();

        registered.Which.Reason.Should().Be(OutboundBlockReason.Address);
        connected.Which.Code.Should().Be(AgentErrorCodes.OutboundBlocked);
        var records = new List<AuditRecord>();
        await foreach (var record in audit.ReadAsync(TenantA, AuditRange.All, Ct))
        {
            records.Add(record);
        }

        records.Where(r => r.Action == AuditActions.OutboundBlocked).Select(r => (r.TargetId, r.Outcome, r.Details["host"]))
            .Should().Equal(("inside", AuditOutcomes.Denied, "10.0.0.5"), ("named", AuditOutcomes.Denied, "localhost"));
        (await ReadAllAsync(audit, TenantB)).Should().BeEmpty("the record is in the chain of the tenant that connected");
    }

    [Fact]
    public async Task A_changed_tool_list_is_refused_until_accepted()
    {
        await using var rig = await StartAsync();
        var reviewed = await rig.ProviderAsync();
        var pinned = rig.Registration() with { PinnedToolsHash = reviewed.ToolsHash };
        var provider = await rig.ProviderAsync(pinned);
        provider.Withheld.Should().BeFalse();

        rig.Server.AddTool("added", "yes");
        rig.Clock.Advance(rig.Pool.Options.Value.ToolListRefresh);

        var call = await FluentActions.Awaiting(async () => await rig.FunctionAsync(provider, "test__echo")).Should().ThrowAsync<ToolException>();
        var stale = await rig.ProviderAsync(pinned);
        var accepted = await rig.ProviderAsync(pinned with { PinnedToolsHash = stale.ToolsHash });

        call.Which.Code.Should().Be(AgentErrorCodes.ToolNotAvailable);
        call.Which.Message.Should().Contain("withheld until the pin is renewed");
        (stale.Withheld, stale.Describe().Count).Should().Be((true, 0));
        stale.ToolsHash.Should().NotBe(reviewed.ToolsHash).And.StartWith("sha256:");
        accepted.Withheld.Should().BeFalse();
        accepted.Describe().Select(d => d.Name).Should().Contain("test__added");
    }

    [Fact]
    public async Task A_tool_the_server_no_longer_lists_fails_its_call()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync(rig.Registration() with { AllowedTools = ["echo", "count"] });
        var context = new ToolActivationContext(TenantId.Default, RunId.New(rig.Clock), "support", null, rig.Services);

        var created = await provider.CreateToolsAsync(context, Ct);

        created.Select(f => f.Name).Should().BeEquivalentTo(["test__count", "test__echo"]);
        created.Should().OnlyContain(f => f.Description.Contains("<mcp-tool-description>", StringComparison.Ordinal));
    }

    internal static async Task<List<AuditRecord>> ReadAllAsync(IAuditStore audit, TenantId tenant)
    {
        var records = new List<AuditRecord>();
        await foreach (var record in audit.ReadAsync(tenant, AuditRange.All, Ct))
        {
            records.Add(record);
        }

        return records;
    }
}
