using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;
using Prism.Agents;
using Prism.Agents.Guardrails;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Hosting;
using Prism.Gateway.Testing;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Studio.Runtime.Guardrails;
using Prism.Studio.Runtime.Secrets;
using Prism.Studio.Runtime.Tools;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T4.7: what the runtime's key providers decide before they reach the database: a reference that is not a workspace's secret, or a
/// workspace's secret asked for by another tenant, goes to the host's provider, or is refused without one; a run's user outside a workspace has no
/// token. A store that cannot be reached is the caller's failure.</summary>
[Trait("Category", "Unit")]
public sealed class StudioKeyEdgeTests
{
    // A data source that is never reached by the cases that decide before the database, and fails at once for those that do not.
    private static readonly NpgsqlDataSource Unreachable = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false;Username=none;Database=none");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ProtectedSecretStore Values() => new(new StudioDataSource(Unreachable), new EphemeralDataProtectionProvider(), TimeProvider.System);

    private sealed class Inner : ISecretProvider
    {
        public List<(string Name, string? Tenant)> Asked { get; } = [];

        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
        {
            Asked.Add((reference.Name, tenant));
            return ValueTask.FromResult(new SecretValue("from-the-operator", "operator"));
        }
    }

    [Fact]
    public async Task What_is_not_a_workspaces_own_secret_goes_to_the_hosts_provider_or_is_refused_without_one()
    {
        var inner = new Inner();
        var provider = new StudioSecretProvider(Values(), inner);

        foreach (var (name, tenant) in new[] { ("vault/orders", (string?)"acme"), ("studio/acme", "acme"), ("studio/Not A Workspace!/orders", null), ("studio/acme/orders", "globex") })
        {
            (await provider.GetAsync(new SecretReference(name), tenant, Ct)).Version.Should().Be("operator");
        }

        inner.Asked.Select(a => a.Name).Should().Equal("vault/orders", "studio/acme", "studio/Not A Workspace!/orders", "studio/acme/orders");
        await FluentActions.Awaiting(() => new StudioSecretProvider(Values(), null).GetAsync(new SecretReference("vault/orders"), null, Ct).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*vault/orders*");
        await FluentActions.Awaiting(() => provider.GetAsync(null!, null, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task A_workspaces_secret_and_a_content_key_are_read_from_the_store_and_its_failure_is_let_through()
    {
        await FluentActions.Awaiting(() => new StudioSecretProvider(Values(), new Inner()).GetAsync(new SecretReference("studio/acme/orders"), null, Ct).AsTask())
            .Should().ThrowAsync<Exception>();
        var keys = new StudioContentKeyProvider(new ContentKeyStore(new StudioDataSource(Unreachable), new EphemeralDataProtectionProvider(), TimeProvider.System));
        await FluentActions.Awaiting(() => keys.GetCurrentKeyAsync(TenantId.System, "content", Ct).AsTask()).Should().ThrowAsync<Exception>();
        await FluentActions.Awaiting(() => keys.GetKeyAsync(new TenantId("acme"), "content", "k1", Ct).AsTask()).Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task A_runs_user_is_a_service_token_of_the_workspace_and_outside_one_there_is_none()
    {
        var tokens = Substitute.For<IServiceTokenSource>();
        tokens.MintAsync(Arg.Any<Principal>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("token");
        var provider = new StudioUserTokenProvider(tokens);
        var user = new RunPrincipal(new UserId("dana"));

        (await provider.GetTokenAsync(new TenantId("acme"), user, "prism-rag", Ct)).Should().Be("token");
        (await provider.GetTokenAsync(new TenantId("Not_A.Workspace"), user, "prism-rag", Ct)).Should().BeNull();
        await FluentActions.Awaiting(() => provider.GetTokenAsync(new TenantId("acme"), null!, "prism-rag", Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await tokens.Received(1).MintAsync(Arg.Is<Principal>(p => p.Workspace == Plans.Acme && p.Subject == "user:dana"), "prism-rag", Arg.Any<CancellationToken>());
    }
}

/// <summary>T2.5: the pack's guardrails at their edges: an identifier the activation does not give, an answer that is absent, a model guardrail
/// without a model or with an answer that holds no JSON, a pattern too slow to check, and nulls and blocks inside a tool call's lists.</summary>
[Trait("Category", "Unit")]
public sealed class GuardrailEdgeTests
{
    private static readonly GuardrailCall Call = new(GuardrailStageOf.Input, new TenantId("acme"), new Prism.Agents.RunId("run_1"));

    private static GuardrailActivation Activation(IServiceProvider? services = null) => new(Plans.Acme, services ?? new ServiceCollection().BuildServiceProvider());

    [Fact]
    public async Task A_factory_answers_to_its_own_identifier_when_the_activation_gives_none_and_refuses_no_activation()
    {
        var guardrail = (IInputGuardrail)new PiiMaskFactory().Create(JsonElement.Parse("{}"), Activation());

        guardrail.Id.Should().Be("pii.mask");
        (await Pack.Input(guardrail, "Nothing personal.")).Should().Be(GuardrailVerdict.Allowed);
        FluentActions.Invoking(() => new PiiMaskFactory().Create(JsonElement.Parse("{}"), null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task An_absent_answer_is_checked_as_null_against_the_declared_output()
    {
        var guardrail = Pack.Make("output.schema", "output", outputSchema: JsonElement.Parse("""{ "type": "object" }"""));

        (await ((IOutputGuardrail)guardrail).CheckAsync(new OutputGuardrailContext(new TenantId("acme"), new Prism.Agents.RunId("run_1"), "agent", 1, null, null, null), CancellationToken.None))
            .Should().BeOfType<GuardrailVerdict.Block>();
        (await Pack.Output(Pack.Make("output.schema", "output", outputSchema: JsonElement.Parse("""{ "type": ["object", "null"] }""")), null)).Should().Be(GuardrailVerdict.Allowed);
    }

    [Fact]
    public async Task A_model_guardrail_without_a_model_or_with_an_answer_without_json_cannot_judge()
    {
        var judge = Pack.Judge(ScriptedResponse.WithText("I would rather not say."), ScriptedResponse.WithText("} backwards {"));

        (await new Probe(judge, null, blockOnError: true).CheckAsync(Input("x"), CancellationToken.None)).Should().BeOfType<GuardrailVerdict.Block>();
        (await new Probe(judge, "scripted/judge", blockOnError: false).CheckAsync(Input("x"), CancellationToken.None)).Should().Be(GuardrailVerdict.Allowed);
        (await new Probe(judge, "route:judges", blockOnError: true).CheckAsync(Input("x"), CancellationToken.None)).Should().BeOfType<GuardrailVerdict.Block>();
        ModelGuardrail.Target("default:chat").Should().Be(new ModelTarget.Default(ModelKind.Chat));
    }

    [Fact]
    public async Task A_pattern_that_cannot_be_checked_in_time_blocks()
    {
        var guardrail = Pack.Make("pattern.block", "input", new { patterns = new object[] { new { label = "runaway", pattern = "^(a+)+$" } } });

        var verdict = await Pack.Input(guardrail, new string('a', 64) + "!");

        verdict.Should().Be(new GuardrailVerdict.Block("The text could not be checked against runaway in time."));
    }

    [Fact]
    public async Task Nulls_in_a_tool_calls_arguments_stay_and_a_block_inside_a_list_decides()
    {
        var mask = Pack.Make("pii.mask", "toolCall", new { kinds = new[] { "email" } }, onFinding: "change");
        var changed = (GuardrailVerdict.Change)await Pack.Call(mask, new { to = new[] { null, "ana@example.com" }, cc = (string?)null });
        changed.Replacement.GetProperty("to")[0].ValueKind.Should().Be(JsonValueKind.Null);
        changed.Replacement.GetProperty("to")[1].GetString().Should().Be("[email]");
        changed.Replacement.GetProperty("cc").ValueKind.Should().Be(JsonValueKind.Null);

        var block = Pack.Make("pattern.block", "toolCall", new { patterns = new[] { "drop table" } });
        (await Pack.Call(block, new { statements = new[] { "select 1", "drop table users" } })).Should().BeOfType<GuardrailVerdict.Block>();
        (await Pack.Call(block, new[] { "fine", "drop table users" })).Should().BeOfType<GuardrailVerdict.Block>();
        var escalating = Pack.Make("topic.allow", "toolCall", new { topics = new[] { "orders" }, model = "scripted/judge" }, onFinding: "escalate",
            services: Pack.Judge(ScriptedResponse.WithText("""{"topic": null, "confidence": 0.9}""")));
        (await Pack.Call(escalating, new { note = "weather" })).Should().BeOfType<GuardrailVerdict.Escalate>("a tool call's escalation stands");
    }

    private static InputGuardrailContext Input(string text) => new(new TenantId("acme"), new Prism.Agents.RunId("run_1"), "agent", [new ChatMessage(ChatRole.User, text)], null);

    // A model guardrail that asks for {"ok": true}; an answer without it cannot judge.
    private sealed class Probe(IServiceProvider services, string? model, bool blockOnError) : ModelGuardrail("probe", "agents.guardrail.probe", services, model, blockOnError)
    {
        protected override async ValueTask<GuardrailVerdict> JudgeAsync(string text, GuardrailCall call, CancellationToken ct) =>
            await AskAsync("Answer {\"ok\": true}.", text, call, ct) is { } answer && answer.TryGetProperty("ok", out _) ? GuardrailVerdict.Allowed : Unjudged();
    }
}

/// <summary>T2.2, T2.3 and T7.3: the runtime's smaller parts at their edges.</summary>
[Trait("Category", "Unit")]
public sealed class RuntimePartEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void An_error_a_planned_function_and_a_short_secret_are_handled_as_their_contracts_say()
    {
        FluentActions.Invoking(() => new AgentBuildException(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new PlannedFunction(null!, (_, _) => ValueTask.FromResult<object?>(null))).Should().Throw<ArgumentNullException>();
        var secrets = new ResolvedSecrets();
        secrets.Add("short", "abc");
        secrets.Add("long", "abcdefgh");
        secrets.Redact("abc abcdefgh").Should().NotContain("abcdefgh").And.StartWith("abc ");
        FluentActions.Invoking(() => Pack.Registry.Create(null!, new GuardrailActivation(Plans.Acme, new ServiceCollection().BuildServiceProvider()))).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => Pack.Registry.Create(new GuardrailPlan("pii.mask", "0123456789abcdef", "input"), null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task A_built_in_tool_without_settings_or_without_a_name_is_refused()
    {
        var source = new BuiltinToolSource();
        ToolPlan Tool(string settings) => new("t", "h")
        {
            Source = new ToolSourcePlan("builtin") { Settings = JsonElement.Parse(settings) },
            Descriptor = new ToolDescriptorPlan { Name = "mine", Description = "d", Risk = "ReadOnly", ParameterSchema = JsonElement.Parse("""{ "type": "object" }""") },
        };

        await FluentActions.Awaiting(() => source.TestAsync(Tool("[]"), Http.Activation(), Ct).AsTask()).Should().ThrowAsync<AgentBuildException>();
        await FluentActions.Awaiting(() => source.TestAsync(Tool("""{ "tool": null }"""), Http.Activation(), Ct).AsTask()).Should().ThrowAsync<AgentBuildException>();
        await FluentActions.Awaiting(() => source.TestAsync(null!, Http.Activation(), Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Only_sys_query_takes_the_users_last_message_and_an_empty_one_gives_nothing()
    {
        (await InstructionValues.FromRequest.ResolveAsync(["sys.query"], [new ChatMessage(ChatRole.User, string.Empty)], Ct)).Should().BeEmpty();
        (await InstructionValues.FromRequest.ResolveAsync(["sys.query"], [new ChatMessage(ChatRole.Assistant, "Hello")], Ct)).Should().BeEmpty();
        (await InstructionValues.FromRequest.ResolveAsync(["env.REGION"], [new ChatMessage(ChatRole.User, "Hello")], Ct)).Should().BeEmpty();
        await FluentActions.Awaiting(() => InstructionValues.FromRequest.ResolveAsync(null!, [], Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => new InstructionsContextProvider(null!, InstructionValues.FromRequest)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_turn_that_is_not_an_object_or_lacks_a_role_or_content_is_still_part_of_the_conversation()
    {
        var history = JsonSerializer.SerializeToElement(new object[] { "loose text", new { content = "No role." }, new { role = "assistant" } });

        AgentNodeExecutor.Message("Review it", history, shared: true).Should().Be("The conversation so far:\nuser: \nuser: No role.\nassistant: \n\nReview it");
        AgentNodeExecutor.Message("Review it", JsonElement.Parse("""{"not":"a list"}"""), shared: true).Should().Be("Review it");
        AgentNodeExecutor.Message("Review it", null, shared: true).Should().Be("Review it");
        FluentActions.Invoking(() => AgentNodeExecutor.Message(null!, null, shared: true)).Should().Throw<ArgumentNullException>();
        AgentNodeExecutor.Shares(JsonElement.Parse("[]")).Should().BeTrue();
    }

    [Fact]
    public void A_verdict_keeps_the_proposal_when_the_gates_input_is_null_and_no_change_when_the_amendment_is_null()
    {
        var proposal = new ApprovalProposal("Refund?", "Amount 12");

        var verdict = ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome { ApprovalId = "a", State = ApprovalState.Approved, ProposedInputJson = "null", ModifiedInputJson = "null" }, proposal);

        verdict.Should().Be(new ApprovalVerdict("approved", null, null, null));
        ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome { ApprovalId = "a", State = ApprovalState.Approved, ModifiedInputJson = """{"title":"Refund?"}""" }, proposal)
            .Modified.Should().BeNull("an amendment without details changes nothing");
        FluentActions.Invoking(() => ApprovalDecisionExecutor.VerdictOf(null, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ApprovalNodeCompiler.Assignee(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Penalties_alone_travel_as_additional_options_and_parameters_without_values_keep_the_defaults()
    {
        AgentDefinition Build(JsonObject parameters) =>
            new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Minimal(p => p["model"] = new JsonObject { ["target"] = "a/b", ["parameters"] = parameters })), Ct).AsTask().Result;

        Build(new JsonObject { ["presencePenalty"] = 0.5 }).Parameters.Additional.Should().ContainKey("PresencePenalty").And.NotContainKey("FrequencyPenalty");
        Build(new JsonObject { ["frequencyPenalty"] = 0.1 }).Parameters.Additional.Should().ContainKey("FrequencyPenalty").And.NotContainKey("PresencePenalty");
        var plain = Build(new JsonObject { ["maxOutputTokens"] = 10 });
        plain.Parameters.MaxOutputTokens.Should().Be(10);
        plain.Parameters.Additional.Should().BeEmpty();

        var withValues = await new AgentPlanBuilderV1([], values: InstructionValues.FromRequest).BuildAsync(Plans.Artefact(Plans.Minimal(p => p["instructions"] = "Answer {{sys.query}}.")), Ct);
        withValues.Should().NotBeNull();
    }

    [Fact]
    public async Task A_sandbox_without_limits_has_none_and_a_destination_that_is_not_host_and_port_is_refused()
    {
        JsonObject Sandbox(JsonObject limits, params string[] destinations) => new()
        {
            ["profile"] = "default",
            ["hash"] = "h",
            ["isolation"] = "SharedKernel",
            ["codeExecution"] = false,
            ["limits"] = limits,
            ["allowedDestinations"] = new JsonArray([.. destinations.Select(d => (JsonNode)JsonValue.Create(d))]),
        };

        var plain = await new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Minimal(p => p["sandbox"] = Sandbox([]))), Ct);
        plain.Sandbox!.Limits.Should().BeNull();
        plain.Sandbox.NetworkDestinations.Should().BeNull();
        await FluentActions.Awaiting(() => new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Minimal(p => p["sandbox"] = Sandbox([], "pypi.org:99999"))), Ct).AsTask())
            .Should().ThrowAsync<AgentBuildException>().Where(e => e.Error.Code == AgentPlanBuilderV1.UnsupportedPart);
    }

    [Fact]
    public async Task A_tool_in_a_runtime_without_tool_sources_is_refused()
    {
        await FluentActions.Awaiting(() => new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Fixture("tools")), Ct).AsTask())
            .Should().ThrowAsync<AgentBuildException>().Where(e => e.Error.Code == AgentPlanBuilderV1.UnknownToolSource);
    }
}

/// <summary>T7.3: where the host has Prism AI Workflow, the observer wraps the notification sink the host registered, however it registered it; the
/// PostgreSQL reader takes its cache's options.</summary>
[Trait("Category", "Unit")]
public sealed class RuntimeRegistrationEdgeTests
{
    private static ServiceProvider Provider(Action<IServiceCollection> host)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IInstanceLauncher>());
        services.AddSingleton(Substitute.For<IEventStore>());
        host(services);
        services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader()));
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_observer_wraps_the_hosts_sink_as_an_instance_a_factory_a_type_or_the_direct_sink()
    {
        var sink = Substitute.For<INotificationSink>();

        using var instance = Provider(s => s.AddSingleton(sink));
        using var factory = Provider(s => s.AddSingleton<INotificationSink>(_ => sink));
        using var type = Provider(s => s.AddSingleton<INotificationSink, DirectNotificationSink>());
        using var none = Provider(_ => { });

        foreach (var provider in new[] { instance, factory, type, none })
        {
            provider.GetRequiredService<INotificationSink>().Should().BeOfType<FlowWaitObserver>();
        }
    }

    [Fact]
    public void The_postgresql_reader_takes_the_options_it_is_given()
    {
        var services = new ServiceCollection();
        var configured = false;

        services.AddPrismStudioRuntime(r => r.UsePostgreSqlArtefacts(o => configured = o is not null));

        configured.Should().BeTrue();
        services.Should().Contain(d => d.ServiceType == typeof(PostgreSqlArtifactReader));
    }
}
