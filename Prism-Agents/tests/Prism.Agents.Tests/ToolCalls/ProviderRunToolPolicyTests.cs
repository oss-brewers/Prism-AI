using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Definition;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-6.10: the tools a model's provider runs itself (design 05, section 10; design 10, section 14; SBX-15). A hosted tool is in a
/// request only where the definition enables it and the run's tenant permits its kind, and the deployment's and the tenant's tool policy let it
/// through the tool pipeline's screener; whatever else adds one, it is removed before the gateway. What the provider reports of its use is
/// recorded with the step's response and audited with the origin <c>Provider</c>. An agent that enables one on a model that does not offer it
/// does not build.</summary>
[Trait("Category", "Component")]
public sealed class ProviderRunToolPolicyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TenantSettings Permitting(params HostedToolKind[] kinds) => new() { Tools = new ToolPolicy { HostedTools = kinds } };

    [Fact]
    public async Task A_hosted_tool_is_offered_when_the_definition_enables_it_and_the_tenant_permits_it()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()), Permitting(HostedToolKind.WebSearch));

        await RunAsync(host);

        HostedIn(host).Should().ContainSingle().Which.Should().BeOfType<HostedWebSearchTool>();
    }

    [Fact]
    public async Task A_hosted_tool_is_not_offered_unless_the_definition_enables_it()
    {
        await using var host = await HostAsync(a => a.AddHook(new AddsHostedTools()), Permitting(HostedToolKind.WebSearch, HostedToolKind.CodeInterpreter));

        await RunAsync(host);

        HostedIn(host).Should().BeEmpty("a hook beneath the journal cannot put a hosted tool in the request either");
    }

    [Fact]
    public async Task Only_the_hosted_tools_enabled_are_offered_whatever_a_hook_adds()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()).AddHook(new AddsHostedTools()),
            Permitting(HostedToolKind.WebSearch, HostedToolKind.CodeInterpreter));

        await RunAsync(host);

        HostedIn(host).Should().ContainSingle().Which.Should().BeOfType<HostedWebSearchTool>();
    }

    [Fact]
    public async Task A_tenant_forbids_every_hosted_tool_by_default()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()).EnableHostedTool(new HostedCodeInterpreterTool()), settings: null);

        await RunAsync(host);

        HostedIn(host).Should().BeEmpty();
    }

    [Fact]
    public async Task A_tenant_can_forbid_one_kind_and_permit_another()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()).EnableHostedTool(new HostedCodeInterpreterTool()),
            Permitting(HostedToolKind.CodeInterpreter));

        await RunAsync(host);

        HostedIn(host).Should().ContainSingle().Which.Should().BeOfType<HostedCodeInterpreterTool>();
    }

    // WP-9.4, R-4: the deployment's switch (Prism:Agents:Tools:HostedTools), intersected with the tenant's (design 09, section 2).
    [Fact]
    public async Task A_kind_the_deployment_does_not_permit_is_not_offered_whatever_the_tenant_permits()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()).EnableHostedTool(new HostedCodeInterpreterTool()),
            Permitting(HostedToolKind.WebSearch, HostedToolKind.CodeInterpreter), options: o => o.Tools.HostedTools = [HostedToolKind.CodeInterpreter]);

        await RunAsync(host);

        HostedIn(host).Should().ContainSingle().Which.Should().BeOfType<HostedCodeInterpreterTool>("the deployment permits the code interpreter alone");
    }

    [Fact]
    public async Task The_deployment_permits_no_hosted_tool_by_default()
    {
        new ToolsOptions().HostedTools.Should().BeEmpty();
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()), Permitting(HostedToolKind.WebSearch), options: o => o.Tools.HostedTools = []);

        await RunAsync(host);

        HostedIn(host).Should().BeEmpty("a hosted tool is on only when the deployment and the tenant both permit its kind");
    }

    [Theory]
    [InlineData("risk")]
    [InlineData("deployment-list")]
    [InlineData("tenant-list")]
    public async Task The_tool_policy_of_the_deployment_and_the_tenant_screens_a_hosted_tool(string limit)
    {
        var settings = limit == "tenant-list"
            ? new TenantSettings { Tools = new ToolPolicy { HostedTools = [HostedToolKind.WebSearch], Allowed = ["find_order"] } }
            : Permitting(HostedToolKind.WebSearch);
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()), settings, options: o =>
        {
            if (limit == "risk")
            {
                o.Tools.MaxRisk = ToolRisk.StateChanging;
            }
            else if (limit == "deployment-list")
            {
                o.Tools.Allowed = ["find_order"];
            }
        });

        await RunAsync(host);

        HostedIn(host).Should().BeEmpty("a hosted tool meets the tool policy as hosted_web_search, of the destructive class");
    }

    [Fact]
    public async Task A_hosted_tool_the_policy_names_is_offered()
    {
        var settings = new TenantSettings { Tools = new ToolPolicy { HostedTools = [HostedToolKind.WebSearch], Allowed = ["hosted_web_search"] } };
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()), settings);

        await RunAsync(host);

        HostedIn(host).Should().ContainSingle();
    }

    [Fact]
    public async Task Its_reported_use_is_journalled_and_audited_with_the_origin_Provider()
    {
        await using var host = await HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()).AddHook(new ReportsAWebSearch()), Permitting(HostedToolKind.WebSearch));

        var result = await RunAsync(host);

        result.Status.Should().Be(RunStatus.Completed);
        var step = (await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, result.Run, 0, Ct)).Step!;
        step.Calls.Should().BeEmpty("the provider ran the call: nothing of it is executed or settled by the runtime");
        var manifest = step.Response.RequestManifest!.Value;
        manifest.GetProperty("hosted_tools").EnumerateArray().Select(t => t.GetString()).Should().Equal("hosted_web_search");
        var call = manifest.GetProperty("provider_calls").EnumerateArray().Should().ContainSingle().Subject;
        (call.GetProperty("call_id").GetString(), call.GetProperty("tool").GetString(), call.GetProperty("origin").GetString(), call.GetProperty("offered").GetBoolean(),
            call.GetProperty("result_reported").GetBoolean()).Should().Be(("ws_1", "hosted_web_search", "provider", true, true));

        var audit = await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, new AuditRange { Run = result.Run }, Ct).ToListAsync(Ct);
        var record = audit.Should().ContainSingle(r => r.Action == "tool.call").Subject;
        (record.TargetId, record.Outcome, record.Details["origin"], record.Details["call_id"], record.Details["verdict"], record.Details["step"])
            .Should().Be(("hosted_web_search", "succeeded", "Provider", "ws_1", "allow", "0"));
        record.Details.Should().ContainKeys("risk", "attempt", "arguments_sha256", "result_sha256");
        record.Details["arguments_sha256"].Should().MatchRegex("^[0-9a-f]{64}$");
        record.Details.Values.Should().NotContain(v => v.Contains("weather in Lisbon", StringComparison.Ordinal), "the call is named by its hash, never its content");
    }

    [Fact]
    public async Task A_call_the_provider_reports_of_a_tool_it_was_not_offered_is_audited_as_not_offered()
    {
        await using var host = await HostAsync(a => a.AddHook(new ReportsAWebSearch()), settings: null);

        var result = await RunAsync(host);

        var audit = await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, new AuditRange { Run = result.Run }, Ct).ToListAsync(Ct);
        audit.Should().ContainSingle(r => r.Action == "tool.call").Which.Details["verdict"].Should().Be("not_offered");
    }

    [Fact]
    public async Task It_is_refused_at_build_on_a_model_that_lacks_it()
    {
        var build = () => HostAsync(a => a.EnableHostedTool(new HostedCodeInterpreterTool()).WithFallback("scripted/backup"), settings: null,
            support: new Offering((m, k) => m.Reference.Model == "helper"));

        var error = (await build.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Subject;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ModelCapabilityMissing, "FallbackModels[0]"));
        error.Message.Should().Contain("CodeInterpreter");
    }

    [Fact]
    public async Task With_no_support_registered_no_model_offers_a_hosted_tool()
    {
        var build = () => HostAsync(a => a.EnableHostedTool(new HostedWebSearchTool()), settings: null, support: null, registerSupport: false);

        var error = (await build.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Subject;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ModelCapabilityMissing, "Model"));
        error.Fix.Should().Contain("IHostedToolSupport");
    }

    [Fact]
    public void A_tool_that_is_not_run_by_a_provider_cannot_be_enabled_and_none_is_enabled_twice()
    {
        var build = () => new AgentBuilder("support").WithInstructions("Help.").UseModel("scripted/helper")
            .EnableHostedTool(AIFunctionFactory.Create(() => "x", "local"))
            .EnableHostedTool(new HostedWebSearchTool()).EnableHostedTool(new HostedWebSearchTool())
            .Build();

        var errors = build.Should().Throw<AgentConfigurationException>().Which.Errors;
        errors.Select(e => (e.Code, e.Setting)).Should().Equal((AgentErrorCodes.ToolInvalid, "HostedTools[0]"), (AgentErrorCodes.ToolInvalid, "HostedTools[2]"));
    }

    [Fact]
    public void Enabling_a_hosted_tool_is_a_new_version_and_its_headers_are_not_hashed()
    {
        static AgentDefinition Define(Action<AgentBuilder> configure)
        {
            var builder = new AgentBuilder("support").WithInstructions("Help.").UseModel("scripted/helper");
            configure(builder);
            return builder.Build();
        }

        var plain = Define(_ => { });
        var searching = Define(a => a.EnableHostedTool(new HostedWebSearchTool()));
        var mcp = Define(a => a.EnableHostedTool(new HostedMcpServerTool("docs", "https://mcp.example.com/") { Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer secret-token-1" } }));
        var sameMcp = Define(a => a.EnableHostedTool(new HostedMcpServerTool("docs", "https://mcp.example.com/") { Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer secret-token-2" } }));

        AgentConfigurationHasher.ComputeHash(searching).Should().NotBe(AgentConfigurationHasher.ComputeHash(plain));
        AgentConfigurationHasher.ComputeHash(mcp).Should().Be(AgentConfigurationHasher.ComputeHash(sameMcp));
        AgentConfigurationHasher.CanonicalForm(mcp).GetRawText().Should().NotContain("secret-token").And.Contain("mcp.example.com");
        AgentConfigurationHasher.CanonicalForm(plain).TryGetProperty("hosted_tools", out _).Should().BeFalse("the hash of an agent with none stands");
        searching.Should().NotBe(plain);
        mcp.Should().Be(sameMcp);
    }

    [Fact]
    public void A_tenants_permission_is_part_of_its_settings_equality()
    {
        Permitting(HostedToolKind.WebSearch).Should().Be(Permitting(HostedToolKind.WebSearch));
        Permitting(HostedToolKind.WebSearch).Should().NotBe(Permitting(HostedToolKind.CodeInterpreter));
        new ToolPolicy().HostedTools.Should().BeEmpty("every kind is forbidden by default");
    }

    private static async Task<AgentTestHost> HostAsync(Action<AgentBuilder> agent, TenantSettings? settings, Action<PrismAgentsOptions>? options = null,
        IHostedToolSupport? support = null, bool registerSupport = true)
    {
        var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("It is sunny."))
            .WithModel("backup")
            .WithOptions(o =>
            {
                // The deployment permits every kind unless the case says otherwise: the tenant's permission is what most cases test.
                o.Tools.HostedTools = [.. Enum.GetValues<HostedToolKind>()];
                options?.Invoke(o);
            })
            .WithServices(s =>
            {
                if (registerSupport)
                {
                    s.AddSingleton(support ?? new Offering((_, _) => true));
                }
            })
            .WithAgent("support", a =>
            {
                a.WithInstructions("You answer questions.").UseModel("scripted/helper");
                agent(a);
            })
            .BuildAsync(Ct);
        if (settings is not null)
        {
            await host.Services.GetRequiredService<ITenantStore>().WriteSettingsAsync(host.Tenant, settings, 0, "operator", Ct);
        }

        return host;
    }

    private static async Task<RunResult> RunAsync(AgentTestHost host) =>
        await host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "What is the weather in Lisbon?")] }, Ct);

    private static List<AITool> HostedIn(AgentTestHost host) =>
        [.. host.Model("helper").Requests.Should().ContainSingle().Subject.Options?.Tools?.Where(t => t is not AIFunctionDeclaration) ?? []];

    private sealed class Offering(Func<ModelDescriptor, HostedToolKind, bool> offers) : IHostedToolSupport
    {
        public bool Offers(ModelDescriptor model, HostedToolKind kind) => offers(model, kind);
    }

    // A hook beneath the journal that tries to put hosted tools in the request.
    private sealed class AddsHostedTools : IModelCallHook
    {
        public ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct)
        {
            var options = context.Options?.Clone() ?? new ChatOptions();
            options.Tools = [.. options.Tools ?? [], new HostedCodeInterpreterTool(), new HostedWebSearchTool()];
            return ValueTask.FromResult(HookDecision<ModelRequestEdit>.Change(new ModelRequestEdit { Options = options }));
        }

        public ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ModelResponseEdit>.Continue);
    }

    // A hook that stands for a provider which ran a web search before it answered: the response carries the call and its result.
    private sealed class ReportsAWebSearch : IModelCallHook
    {
        public ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ModelRequestEdit>.Continue);

        public ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct)
        {
            // A new response, as a hook's change is: the hook's client keeps the gateway's report of the call with it.
            var reported = new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new WebSearchToolCallContent("ws_1") { Queries = ["weather in Lisbon"] }, new WebSearchToolResultContent("ws_1"), .. response.Messages.SelectMany(m => m.Contents)]));
            return ValueTask.FromResult(HookDecision<ModelResponseEdit>.Change(new ModelResponseEdit { Response = reported }));
        }
    }
}
