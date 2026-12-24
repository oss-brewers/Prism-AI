using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Declarative;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Declarative.Tests;

/// <summary>WP-8.8: agents declared in configuration (design 04, section 2.3; EXT-4): a declared definition is the definition built in code, by
/// its hash; configuration names tools and context providers that code registered and an unknown one stops the start with its key; every
/// validation error names its key; and a changed definition is a new version while a run in flight keeps its own.</summary>
[Trait("Category", "Component")]
public sealed class DeclarativeAgentTests
{
    private static readonly AIFunction Find = AIFunctionFactory.Create((string number) => $"order {number}: shipped", "find_order", "Finds an order.");
    private static readonly AIFunction Refund = AIFunctionFactory.Create((string number) => "refunded", "refund_order", "Refunds an order.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string?> Support(string instructions = "You resolve order problems.") => new()
    {
        ["Prism:Agents:Agents:support:Instructions"] = instructions,
        ["Prism:Agents:Agents:support:Description"] = "Orders.",
        ["Prism:Agents:Agents:support:Model"] = "scripted/helper",
        ["Prism:Agents:Agents:support:FallbackModels:0"] = "scripted/backup",
        ["Prism:Agents:Agents:support:Parameters:Temperature"] = "0.2",
        ["Prism:Agents:Agents:support:Parameters:MaxOutputTokens"] = "800",
        ["Prism:Agents:Agents:support:Parameters:StopSequences:0"] = "END",
        ["Prism:Agents:Agents:support:Tools:0"] = "find_order",
        ["Prism:Agents:Agents:support:Tools:1"] = "refund_order",
        ["Prism:Agents:Agents:support:Tools:2"] = "cancel_order",
        ["Prism:Agents:Agents:support:ContextProviders:0"] = "notes",
        ["Prism:Agents:Agents:support:Limits:MaxSteps"] = "12",
        ["Prism:Agents:Agents:support:Limits:MaxActiveTime"] = "00:05:00",
        ["Prism:Agents:Agents:support:Approvals:0:Tools:0"] = "refund_order",
        ["Prism:Agents:Agents:support:Approvals:0:Approvers:0"] = "group:support-leads",
        ["Prism:Agents:Agents:support:Approvals:0:Expiry"] = "01:00:00",
        ["Prism:Agents:Agents:support:Approvals:1:MinimumRisk"] = "Destructive",
        ["Prism:Agents:Agents:support:Approvals:1:Approvers:0"] = "group:admins",
    };

    private static void InCode(AgentBuilder agent) => agent
        .WithInstructions("You resolve order problems.")
        .WithDescription("Orders.")
        .UseModel("scripted/helper")
        .WithFallback("scripted/backup")
        .WithParameters(p => p with { Temperature = 0.2f, MaxOutputTokens = 800, StopSequences = ["END"] })
        .AddTool(Find, ToolRisk.ReadOnly)
        .AddTool(Refund, ToolRisk.StateChanging)
        .AddTools(new Orders(), "cancel_order")
        .AddContextProvider(new Notes())
        .WithLimits(l => l with { MaxSteps = 12, MaxActiveTime = TimeSpan.FromMinutes(5) })
        .RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads").ExpiresAfter(TimeSpan.FromHours(1)))
        .RequireApproval(r => r.ForRisk(ToolRisk.Destructive).AssignTo("group:admins"));

    [Fact]
    public async Task A_definition_in_configuration_equals_the_same_definition_built_in_code_by_hash()
    {
        await using var declared = await HostAsync(Support());
        await using var coded = await AgentTestHost.Create().WithModel("helper").WithModel("backup").WithAgent("support", InCode).BuildAsync(Ct);

        var fromConfiguration = await declared.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, declared.Tenant, Ct);
        var fromCode = await coded.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, coded.Tenant, Ct);

        fromConfiguration!.ConfigHash.Should().Be(fromCode!.ConfigHash);
        fromConfiguration.Version.Should().Be(fromCode.Version);
        fromConfiguration.Definition.Should().Be(fromCode.Definition with { Context = fromConfiguration.Definition.Context });
        fromConfiguration.Definition.Tools.Select(t => (t.Name, t.Descriptor.Risk))
            .Should().Equal(("find_order", ToolRisk.ReadOnly), ("refund_order", ToolRisk.StateChanging), ("cancel_order", ToolRisk.Destructive));
    }

    [Fact]
    public async Task A_declared_agent_runs()
    {
        await using var host = await HostAsync(Support(), ScriptedSteps.Answer("It shipped."));
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is order 42?")] }, Ct);
        handle.Id.Value.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task An_unknown_tool_name_fails_start_up_with_its_key()
    {
        var settings = Support();
        settings["Prism:Agents:Agents:support:Tools:0"] = "find_everything";
        var start = () => HostAsync(settings);

        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ToolInvalid, "Prism:Agents:Agents:support:Tools:0"));
        error.Message.Should().Contain("find_everything");
        error.Fix.Should().Contain("refund_order").And.Contain("cancel_order");
    }

    [Fact]
    public async Task Every_validation_error_names_its_key_and_all_are_reported_at_once()
    {
        var settings = Support(instructions: " ");
        settings["Prism:Agents:Agents:support:Limits:MaxSteps"] = "0";
        settings["Prism:Agents:Agents:support:Limits:MaxTokens"] = "many";
        settings["Prism:Agents:Agents:support:Limits:MaxActiveTime"] = "soon";
        settings["Prism:Agents:Agents:support:Approvals:0:Approvers:0"] = null;
        settings["Prism:Agents:Agents:support:Approvals:1:MinimumRisk"] = "Catastrophic";
        settings["Prism:Agents:Agents:support:Instrucions"] = "typo";
        settings["Prism:Agents:Agents:support:Parameters:Temprature"] = "1";
        settings["Prism:Agents:Agents:support:ContextProviders:1"] = "diary";
        settings["Prism:Agents:Agents:support:Route"] = "fast";
        var start = () => HostAsync(settings);

        var errors = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors;
        errors.Select(e => e.Setting).Should().BeEquivalentTo(
        [
            "Prism:Agents:Agents:support:Instructions",
            "Prism:Agents:Agents:support:Limits:MaxSteps",
            "Prism:Agents:Agents:support:Limits:MaxTokens",
            "Prism:Agents:Agents:support:Limits:MaxActiveTime",
            "Prism:Agents:Agents:support:Approvals:0",
            "Prism:Agents:Agents:support:Approvals:1:MinimumRisk",
            "Prism:Agents:Agents:support:Approvals:1",
            "Prism:Agents:Agents:support:Instrucions",
            "Prism:Agents:Agents:support:Parameters:Temprature",
            "Prism:Agents:Agents:support:ContextProviders:1",
            "Prism:Agents:Agents:support:Route",
        ]);
        errors.Should().OnlyContain(e => e.Setting.StartsWith("Prism:Agents:Agents:support:", StringComparison.Ordinal) && e.Fix.Length > 0);
    }

    [Fact]
    public async Task A_limit_above_the_deployments_ceiling_found_by_the_catalogue_names_its_key()
    {
        var settings = Support();
        settings["Prism:Agents:Agents:support:Limits:MaxSteps"] = "5000";
        var start = () => HostAsync(settings);
        (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle(e => e.Setting == "Prism:Agents:Agents:support:Limits:MaxSteps");
    }

    [Fact]
    public async Task A_reload_creates_a_new_version_and_leaves_runs_in_flight_alone()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(Support());
        await using var host = await HostAsync(configuration);
        var catalog = host.Services.GetRequiredService<IAgentCatalog>();
        var before = await catalog.FindAsync("support", null, host.Tenant, Ct);

        configuration["Prism:Agents:Agents:support:Instructions"] = "You resolve order problems, briefly.";
        var after = await catalog.FindAsync("support", null, host.Tenant, Ct);

        after!.Version.Should().NotBe(before!.Version, "a changed definition is a new version by its hash");
        after.Definition.Instructions.Should().Be("You resolve order problems, briefly.");
        var inFlight = await catalog.FindAsync("support", before.Version, host.Tenant, Ct);
        inFlight!.Definition.Instructions.Should().Be("You resolve order problems.", "a run in flight resumes with the version it started with");
        var versions = await host.Services.GetRequiredService<IAgentVersionStore>().ListAsync("support", Ct);
        versions.Select(v => v.Version).Should().Contain([before.Version, after.Version], "each version is traceable");
    }

    [Fact]
    public async Task A_name_the_configuration_does_not_declare_is_not_the_sources_and_an_agent_in_code_wins()
    {
        await using var host = await AgentTestHost.Create().WithModel("helper").WithModel("backup")
            .WithAgent("support", a => a.WithInstructions("From code.").UseModel("scripted/helper"))
            .WithServices(s => Register(s, new ConfigurationBuilder().AddInMemoryCollection(Support()).Build())).BuildAsync(Ct);
        var source = host.Services.GetRequiredService<ConfigurationAgentDefinitionSource>();

        (await source.FindAsync("billing", null, host.Tenant, Ct)).Should().BeNull();
        source.Names.Should().Equal("support");
        (await host.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, host.Tenant, Ct))!.Definition.Instructions.Should().Be("From code.");
    }

    [Fact]
    public void An_error_of_the_definition_is_keyed_by_its_member()
    {
        ConfigurationError Key(string setting) => ConfigurationAgentDefinitionSource.KeyOf("a", new ConfigurationError("c", setting, "m", "f"), ["x", "y"]);
        Key("Limits:MaxSteps").Setting.Should().Be("Prism:Agents:Agents:a:Limits:MaxSteps");
        Key("Parameters.ReasoningEffort").Setting.Should().Be("Prism:Agents:Agents:a:Parameters:ReasoningEffort");
        Key("Tools[y].Risk").Setting.Should().Be("Prism:Agents:Agents:a:Tools:1:Risk");
        Key("Tools[z]").Setting.Should().Be("Prism:Agents:Agents:a:Tools");
        Key("Approvals.Rules[2]").Setting.Should().Be("Prism:Agents:Agents:a:Approvals:2");
        Key("FallbackModels[0]").Setting.Should().Be("Prism:Agents:Agents:a:FallbackModels:0");
        Key("Prism:Agents:Agents:a:Model").Setting.Should().Be("Prism:Agents:Agents:a:Model");
    }

    [Fact]
    public async Task A_declared_agent_enables_a_hosted_tool_by_its_kind_as_one_built_in_code_does()
    {
        var settings = Support();
        settings["Prism:Agents:Agents:support:HostedTools:0"] = "CodeInterpreter";
        settings["Prism:Agents:Agents:support:HostedTools:1"] = "websearch";
        await using var declared = await HostAsync(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), offersHostedTools: true);
        await using var coded = await AgentTestHost.Create().WithModel("helper").WithModel("backup").WithOptions(PermitHostedTools)
            .WithServices(s => s.AddSingleton<IHostedToolSupport>(new OffersEvery()))
            .WithAgent("support", a => InCode(a.EnableHostedTool(new HostedCodeInterpreterTool()).EnableHostedTool(new HostedWebSearchTool()))).BuildAsync(Ct);

        var fromConfiguration = await declared.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, declared.Tenant, Ct);
        var fromCode = await coded.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, coded.Tenant, Ct);

        fromConfiguration!.Definition.HostedTools.Select(HostedTools.KindOf).Should().Equal(HostedToolKind.CodeInterpreter, HostedToolKind.WebSearch);
        fromConfiguration.ConfigHash.Should().Be(fromCode!.ConfigHash, "configuration and code enable the same tools");
    }

    [Theory]
    [InlineData("McpServer", "address")]
    [InlineData("Telepathy", "not a kind")]
    public async Task A_hosted_tool_configuration_cannot_enable_fails_start_up_with_its_key(string kind, string message)
    {
        var settings = Support();
        settings["Prism:Agents:Agents:support:HostedTools:0"] = kind;
        var start = () => HostAsync(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), offersHostedTools: true);

        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ConfigurationInvalid, "Prism:Agents:Agents:support:HostedTools:0"));
        error.Message.Should().Contain(message);
    }

    // The integration pass of 2026-12-24 (third): R-4's deployment list against declared hosted tools. A declared hosted tool starts as one built in
    // code does, and is offered only when the deployment permits its kind, which by default it does not, whatever the tenant permits.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_declared_hosted_tool_is_offered_only_when_the_deployment_permits_its_kind_and_by_default_it_does_not(bool deploymentPermits)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Agents:support:Instructions"] = "You answer questions.",
            ["Prism:Agents:Agents:support:Model"] = "scripted/helper",
            ["Prism:Agents:Agents:support:HostedTools:0"] = "WebSearch",
        }).Build();
        await using var host = await AgentTestHost.Create().WithModel("helper", ScriptedSteps.Answer("It is sunny."))
            .WithOptions(o =>
            {
                if (deploymentPermits)
                {
                    o.Tools.HostedTools = [HostedToolKind.WebSearch];
                }
            })
            .WithServices(s =>
            {
                Register(s, configuration);
                s.AddSingleton<IHostedToolSupport>(new OffersEvery());
            }).BuildAsync(Ct);
        await host.Services.GetRequiredService<Storage.ITenantStore>().WriteSettingsAsync(host.Tenant,
            new TenantSettings { Tools = new ToolPolicy { HostedTools = [HostedToolKind.WebSearch] } }, 0, "operator", Ct);

        var result = await host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "What is the weather in Lisbon?")] }, Ct);

        result.Output.Should().Be("It is sunny.");
        var hosted = host.Model("helper").Requests.Should().ContainSingle().Subject.Options?.Tools?.Where(t => t is not AIFunctionDeclaration).ToList() ?? [];
        if (deploymentPermits)
        {
            hosted.Should().ContainSingle().Which.Should().BeOfType<HostedWebSearchTool>();
        }
        else
        {
            hosted.Should().BeEmpty("Prism:Agents:Tools:HostedTools permits no kind by default, and the tenant's permission alone does not turn one on");
        }
    }

    private static void PermitHostedTools(PrismAgentsOptions options) => options.Tools.HostedTools = [.. Enum.GetValues<HostedToolKind>()];

    private static Task<AgentTestHost> HostAsync(IConfiguration configuration, bool offersHostedTools) =>
        AgentTestHost.Create().WithModel("helper").WithModel("backup").WithOptions(PermitHostedTools)
            .WithServices(s =>
            {
                Register(s, configuration);
                if (offersHostedTools)
                {
                    s.AddSingleton<IHostedToolSupport>(new OffersEvery());
                }
            }).BuildAsync(Ct);

    private sealed class OffersEvery : IHostedToolSupport
    {
        public bool Offers(Prism.Gateway.ModelDescriptor model, HostedToolKind kind) => true;
    }

    private static Task<AgentTestHost> HostAsync(Dictionary<string, string?> settings, params ScriptedResponse[] script) =>
        HostAsync(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), script);

    private static Task<AgentTestHost> HostAsync(IConfiguration configuration, params ScriptedResponse[] script) =>
        AgentTestHost.Create().WithModel("helper", script).WithModel("backup").WithServices(s => Register(s, configuration)).BuildAsync(Ct);

    private static void Register(IServiceCollection services, IConfiguration configuration) =>
        new PrismAgentsBuilder(services).AddDeclarativeAgents(configuration).AddNamedTool(Find, ToolRisk.ReadOnly).AddNamedTool(Refund, ToolRisk.StateChanging)
            .AddNamedContextProvider("notes", _ => new Notes()).Services.AddSingleton<IToolProvider>(new Orders());

    private sealed class Orders : IToolProvider
    {
        public string Name => "orders";

        public IReadOnlyList<ToolDescriptor> Describe() =>
            [new ToolDescriptor { Name = "cancel_order", Description = "Cancels an order.", Risk = ToolRisk.Destructive, ParameterSchema = AIFunctionFactory.Create((string number) => "x").JsonSchema }];

        public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AIFunction>>([AIFunctionFactory.Create((string number) => "cancelled", "cancel_order")]);
    }

    private sealed class Notes : AIContextProvider
    {
        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) => ValueTask.FromResult(new AIContext());
    }
}
