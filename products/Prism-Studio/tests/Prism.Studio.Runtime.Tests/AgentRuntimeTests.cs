using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Prism.Agents;
using Prism.Agents.Contexts;
using Prism.Agents.Definition;
using Prism.Agents.Guardrails;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime.Tests;

/// <summary>Plans and artefacts for the runtime's tests.</summary>
internal static class Plans
{
    public static readonly WorkspaceId Acme = new("acme");

    public static JsonObject Fixture(string name) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "plans", "agents", name + ".json")))!.AsObject();

    public static PublishedArtefact Artefact(JsonObject plan, WorkspaceId? workspace = null, string? version = null, DateTimeOffset? expiresAt = null)
    {
        var ws = workspace ?? Acme;
        var read = AgentPlanReader.Read(Encoding.UTF8.GetBytes(plan.ToJsonString()));
        var bytes = AgentPlanWriter.Write(read);
        var v = version ?? AgentPlanVersion.Of(ws, read);
        return new PublishedArtefact(ws, new ArtefactRef(ArtefactKind.Agent, read.Name, v))
        {
            Schema = AgentPlan.Schema,
            Content = bytes,
            ContentHash = Canvas.Canonical.Hash(JsonNode.Parse(bytes)),
            ExpiresAt = expiresAt,
        };
    }

    public static JsonObject Minimal(Action<JsonObject>? change = null)
    {
        var plan = Fixture("minimal");
        change?.Invoke(plan);
        return plan;
    }
}

/// <summary>A reader over artefacts held in memory, counting its reads.</summary>
internal sealed class MemoryReader(params PublishedArtefact[] artefacts) : IPublishedArtifactReader
{
    public int Reads { get; private set; }

    public Exception? Failure { get; set; }

    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct)
    {
        Reads++;
        return Failure is { } failure ? throw failure : ValueTask.FromResult(artefacts.FirstOrDefault(a => a.Workspace == workspace && a.Ref == reference));
    }

    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct)
    {
        Reads++;
        var found = artefacts.Where(a => a.Workspace == workspace && a.Ref.Name == pinnedName).ToList();
        return ValueTask.FromResult(found.Count == 1 ? found[0] : null);
    }

    public ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct) => ValueTask.FromResult<Stream?>(null);
}

/// <summary>T2.2: the agent source answers null for what is not Studio's to build, lets the store's failure through, and builds an artefact once.</summary>
public sealed class StudioAgentSourceTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (StudioAgentSource Source, MemoryReader Reader, int[] Builds) Source(params PublishedArtefact[] artefacts)
    {
        var reader = new MemoryReader(artefacts);
        var builds = new int[1];
        var builder = Substitute.For<IAgentPlanBuilder>();
        builder.Schema.Returns(AgentPlan.Schema);
        builder.BuildAsync(Arg.Any<PublishedArtefact>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            builds[0]++;
            return new AgentPlanBuilderV1([]).BuildAsync(c.Arg<PublishedArtefact>(), Ct);
        });
        return (new StudioAgentSource(reader, new AgentPlanBuilders([builder]), new BuiltDefinitionCache(TimeProvider.System)), reader, builds);
    }

    [Fact]
    public async Task A_published_agent_is_found_by_name_and_version_and_built_once()
    {
        var artefact = Plans.Artefact(Plans.Minimal());
        var (source, _, builds) = Source(artefact);
        var first = await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct);
        var second = await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct);
        first!.Name.Should().Be("support--triage");
        first.Version.Should().Be(artefact.Ref.Version);
        second.Should().BeSameAs(first);
        builds[0].Should().Be(1);
    }

    [Fact]
    public async Task What_is_not_studios_to_build_is_null()
    {
        var artefact = Plans.Artefact(Plans.Minimal());
        var other = artefact with { Schema = "prism.studio/agent/9", Ref = artefact.Ref with { Version = "v9" } };
        var (source, reader, _) = Source(artefact, other);
        (await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, TenantId.System, Ct)).Should().BeNull();
        (await source.FindAsync("Not A Name", artefact.Ref.Version, new TenantId("acme"), Ct)).Should().BeNull();
        (await source.FindAsync(artefact.Ref.Name, null, new TenantId("acme"), Ct)).Should().BeNull();
        (await source.FindAsync(artefact.Ref.Name, "nothing", new TenantId("acme"), Ct)).Should().BeNull();
        (await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("globex"), Ct)).Should().BeNull();
        (await source.FindAsync(artefact.Ref.Name, "v9", new TenantId("acme"), Ct)).Should().BeNull();
        reader.Reads.Should().Be(3);
    }

    [Fact]
    public async Task A_pinned_name_without_a_version_resolves_to_its_one_artefact()
    {
        var pinned = Plans.Artefact(Plans.Minimal(p => p["name"] = ArtefactNames.Pinned("support--triage", "0123456789abcdef")));
        var (source, _, _) = Source(pinned);
        (await source.FindAsync(pinned.Ref.Name, null, new TenantId("acme"), Ct))!.Name.Should().Be(pinned.Ref.Name);
    }

    [Fact]
    public async Task A_store_that_cannot_be_reached_is_an_exception_not_a_null()
    {
        var artefact = Plans.Artefact(Plans.Minimal());
        var (source, reader, _) = Source(artefact);
        reader.Failure = new ArtefactStoreUnavailableException("down", new TimeoutException());
        await FluentActions.Awaiting(async () => await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct))
            .Should().ThrowAsync<ArtefactStoreUnavailableException>();
    }
}

/// <summary>T2.2: each core part of a plan reaches the definition.</summary>
public sealed class AgentPlanBuilderTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static ValueTask<AgentDefinition> Build(JsonObject plan, params IAgentPlanContributor[] contributors) =>
        new AgentPlanBuilderV1(contributors).BuildAsync(Plans.Artefact(plan), Ct);

    [Fact]
    public async Task The_core_parts_reach_the_definition()
    {
        var definition = await Build(Plans.Minimal(p =>
        {
            p["description"] = "Triage.";
            p["model"] = new JsonObject
            {
                ["target"] = "openai/gpt",
                ["fallbacks"] = new JsonArray("anthropic/claude", "ollama/llama"),
                ["parameters"] = new JsonObject { ["temperature"] = 0.25, ["topP"] = 0.5, ["maxOutputTokens"] = 300, ["reasoningEffort"] = "low", ["presencePenalty"] = 0.5, ["frequencyPenalty"] = 0.1 },
            };
            p["limits"] = new JsonObject { ["maxSteps"] = 7, ["maxTokens"] = 1000, ["maxCost"] = 0.25, ["maxActiveTime"] = "00:01:00", ["maxDepth"] = 1, ["maxAgents"] = 2 };
            p["output"] = new JsonObject { ["mode"] = "schema", ["name"] = "answer", ["schema"] = new JsonObject { ["type"] = "object" }, ["schemaMode"] = "Validated" };
            p["compaction"] = new JsonObject { ["strategy"] = "drop-oldest", ["keepTurns"] = 5 };
            p["outputRelease"] = "AfterGuardrails";
        }));
        definition.Description.Should().Be("Triage.");
        definition.Model.Should().Be(new ModelTarget.Model(new ModelRef("openai", "gpt")));
        definition.FallbackModels.Select(m => m.ToString()).Should().Equal("anthropic/claude", "ollama/llama");
        definition.Parameters.Temperature.Should().Be(0.25f);
        definition.Parameters.TopP.Should().Be(0.5f);
        definition.Parameters.MaxOutputTokens.Should().Be(300);
        definition.Parameters.ReasoningEffort.Should().Be("low");
        definition.Parameters.Additional.Should().ContainKeys("PresencePenalty", "FrequencyPenalty");
        definition.Limits.MaxSteps.Should().Be(7);
        definition.Limits.MaxTokens.Should().Be(1000);
        definition.Limits.MaxCost.Should().Be(0.25m);
        definition.Limits.MaxActiveTime.Should().Be(TimeSpan.FromMinutes(1));
        definition.Limits.MaxDepth.Should().Be(1);
        definition.Limits.MaxAgents.Should().Be(2);
        definition.Output!.Name.Should().Be("answer");
        definition.Output.Mode.Should().Be(OutputMode.Validated);
        definition.Context.Strategy.Should().NotBeNull();
        definition.Guardrails.Release.Should().Be(OutputRelease.AfterGuardrails);
    }

    [Theory]
    [InlineData("route:fast")]
    [InlineData("default:chat")]
    public async Task A_route_and_a_default_are_targets_of_their_own(string target)
    {
        var definition = await Build(Plans.Minimal(p => p["model"] = new JsonObject { ["target"] = target }));
        definition.Model.Should().Be(target.StartsWith("route:", StringComparison.Ordinal) ? new ModelTarget.Route("fast") : new ModelTarget.Default(ModelKind.Chat));
    }

    [Fact]
    public void The_builders_are_found_by_schema()
    {
        var builders = new AgentPlanBuilders([new AgentPlanBuilderV1([])]);
        builders.Schemas.Should().Equal(AgentPlan.Schema);
        builders.For(AgentPlan.Schema).Should().BeOfType<AgentPlanBuilderV1>();
        builders.For("prism.studio/agent/9").Should().BeNull();
    }

    [Fact]
    public async Task A_summary_is_written_by_the_agents_own_model() =>
        (await Build(Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "openai/gpt" };
            p["compaction"] = new JsonObject { ["strategy"] = "summarise", ["keepTurns"] = 3 };
        }))).Context.Strategy.Should().NotBeNull();

    [Theory]
    [InlineData("none")]
    [InlineData("sliding-window")]
    [InlineData("summarise")]
    [InlineData("automatic")]
    public async Task Each_compaction_strategy_is_one_of_prism_agents(string strategy) =>
        (await Build(Plans.Minimal(p => p["compaction"] = new JsonObject { ["strategy"] = strategy }))).Context.Strategy.Should().NotBeNull();

    [Fact]
    public async Task An_unknown_compaction_strategy_is_refused() =>
        await FluentActions.Awaiting(async () => await Build(Plans.Minimal(p => p["compaction"] = new JsonObject { ["strategy"] = "forget" })))
            .Should().ThrowAsync<AgentBuildException>().Where(e => e.Error.Code == AgentPlanBuilderV1.UnsupportedPart);

    [Fact]
    public async Task Instructions_with_references_get_a_provider_and_plain_ones_none()
    {
        (await Build(Plans.Minimal())).Context.Registrations.Should().BeEmpty();
        var definition = await Build(Plans.Minimal(p => p["instructions"] = "Answer {{sys.query}} for {{env.COMPANY}}."));
        definition.Instructions.Should().Be("Answer {{sys.query}} for {{env.COMPANY}}.");
        definition.Context.Registrations.Should().ContainSingle().Which.Options.Key.Should().Be(InstructionsContextProvider.Key);
    }

    // T8.4: skills are read through the artefact reader's blobs, so a runtime without one refuses a plan with skills by name.
    [Fact]
    public async Task A_plan_with_skills_needs_a_reader_of_artefacts() =>
        await FluentActions.Awaiting(async () => await Build(Plans.Minimal(p => p["skills"] = new JsonArray(new JsonObject { ["name"] = "refund-rules", ["version"] = new string('a', 64) }))))
            .Should().ThrowAsync<AgentBuildException>().Where(e => e.Error.Code == AgentPlanBuilderV1.SkillsUnavailable && e.Message.Contains("skills", StringComparison.Ordinal));

    [Fact]
    public async Task A_plan_with_skills_gets_their_provider_and_tools()
    {
        var reader = new MemoryReader();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddSingleton<IPublishedArtifactReader>(reader).BuildServiceProvider();
        var definition = await new AgentPlanBuilderV1([], services: services).BuildAsync(Plans.Artefact(Plans.Minimal(p =>
            p["skills"] = new JsonArray(new JsonObject { ["name"] = "refund-rules", ["version"] = new string('a', 64), ["description"] = "Refunds." }))), Ct);

        definition.Context.Registrations.Should().ContainSingle().Which.Options.Key.Should().Be(Skills.StudioSkills.ProviderKey);
        definition.Tools.Select(t => t.Name).Should().Equal(Skills.StudioSkills.LoadSkillTool, Skills.StudioSkills.ReadResourceTool);
        reader.Reads.Should().Be(0);
    }

    [Fact]
    public async Task A_context_layer_needs_a_contributor()
    {
        var plan = Plans.Minimal(p => p["context"] = new JsonArray(new JsonObject { ["kind"] = "knowledge", ["binding"] = "main" }));
        await FluentActions.Awaiting(async () => await Build(plan)).Should().ThrowAsync<AgentBuildException>()
            .Where(e => e.Error.Code == StudioErrors.ContextUnavailable);

        var contributor = Substitute.For<IAgentPlanContributor>();
        contributor.Handles(Arg.Any<AgentPlan>()).Returns(true);
        var definition = await Build(plan, contributor);
        definition.Name.Should().Be("support--triage");
        await contributor.Received(1).ApplyAsync(Arg.Is<AgentPlan>(p => p.Context.Count == 1), Arg.Any<AgentBuilder>(),
            Arg.Is<AgentBuildContext>(c => c.Workspace == Plans.Acme), Arg.Any<CancellationToken>());
    }
}

/// <summary>T2.2: two builds of one artefact give definitions that Prism-Agents hashes alike (L05, section 3.1).</summary>
public sealed class TwoBuildsEqualTests
{
    public static TheoryData<string> CorePlans() =>
    [
        Plans.Minimal().ToJsonString(),
        Plans.Minimal(p => p["instructions"] = "Answer {{sys.query}}.").ToJsonString(),
        Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "route:fast", ["fallbacks"] = new JsonArray("a/b"), ["parameters"] = new JsonObject { ["temperature"] = 0.1 } };
            p["limits"] = new JsonObject { ["maxSteps"] = 3 };
            p["output"] = new JsonObject { ["mode"] = "schema", ["name"] = "o", ["schema"] = new JsonObject { ["type"] = "object" } };
            p["compaction"] = new JsonObject { ["strategy"] = "summarise" };
        }).ToJsonString(),
    ];

    [Theory]
    [MemberData(nameof(CorePlans))]
    public async Task Two_builds_hash_alike(string plan)
    {
        var artefact = Plans.Artefact(JsonNode.Parse(plan)!.AsObject());
        var first = await new AgentPlanBuilderV1([]).BuildAsync(artefact, CancellationToken.None);
        var second = await new AgentPlanBuilderV1([]).BuildAsync(artefact, CancellationToken.None);
        AgentConfigurationHasher.ComputeHash(first).Should().Be(AgentConfigurationHasher.ComputeHash(second));
        AgentConfigurationHasher.VersionOf(first).Should().Be(artefact.Ref.Version);
    }
}

/// <summary>T2.2: the references of the instructions are bound for each step from the run's request.</summary>
public sealed class InstructionsTests
{
    [Fact]
    public void A_template_lists_its_references_once_in_order()
    {
        InstructionsTemplate.Parse("Hi {{ sys.query }}, see {{env.COMPANY}} and {{sys.query}}; not {{other.x}} or {{sys}}.").References
            .Should().Equal("sys.query", "env.COMPANY");
    }

    [Fact]
    public async Task The_query_is_the_users_last_message_and_an_unbound_reference_is_left_out()
    {
        var values = await InstructionValues.FromRequest.ResolveAsync(["sys.query", "conv.priority"],
            [new ChatMessage(ChatRole.User, "first"), new ChatMessage(ChatRole.Assistant, "ok"), new ChatMessage(ChatRole.User, "second")], CancellationToken.None);
        values.Should().Equal(new Dictionary<string, string> { ["sys.query"] = "second" });
        (await InstructionValues.FromRequest.ResolveAsync(["conv.priority"], [], CancellationToken.None)).Should().BeEmpty();
    }
}

/// <summary>T2.2: built definitions are kept once, at most so many, and a test artefact's until its expiry.</summary>
public sealed class BuiltDefinitionCacheTests
{
    private static readonly AgentDefinition Definition = new AgentBuilder("support--triage").WithInstructions("x").UseModel("a/b").Build();

    [Fact]
    public async Task Concurrent_lookups_wait_for_one_build_and_a_failed_build_is_not_kept()
    {
        var cache = new BuiltDefinitionCache(TimeProvider.System);
        var artefact = Plans.Artefact(Plans.Minimal());
        var builds = 0;
        var gate = new TaskCompletionSource<AgentDefinition>();
        var first = cache.GetOrBuildAsync(artefact, async () => { builds++; return await gate.Task; });
        var second = cache.GetOrBuildAsync(artefact, async () => { builds++; return await gate.Task; });
        gate.SetResult(Definition);
        (await first).Should().BeSameAs(await second);
        builds.Should().Be(1);

        var failing = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "other"));
        await FluentActions.Awaiting(async () => await cache.GetOrBuildAsync(failing, () => throw new InvalidOperationException("broken")))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(async () => await cache.GetOrBuildAsync(failing, async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("broken later");
        })).Should().ThrowAsync<InvalidOperationException>();
        cache.Count.Should().Be(1);
        (await cache.GetOrBuildAsync(failing, () => ValueTask.FromResult(Definition))).Should().BeSameAs(Definition);
    }

    [Fact]
    public async Task The_least_recently_used_leaves_first_and_a_test_artefact_at_its_expiry()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var cache = new BuiltDefinitionCache(time, capacity: 2);
        var a = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "a"));
        var b = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "b"));
        var c = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "c"), expiresAt: DateTimeOffset.UnixEpoch.AddMinutes(1));
        var builds = 0;
        ValueTask<AgentDefinition> Build()
        {
            builds++;
            return ValueTask.FromResult(new AgentBuilder("support--triage").WithInstructions("x").UseModel("a/b").Build());
        }

        await cache.GetOrBuildAsync(a, Build);
        await cache.GetOrBuildAsync(b, Build);
        await cache.GetOrBuildAsync(a, Build);
        await cache.GetOrBuildAsync(c, Build);
        cache.Count.Should().Be(2);
        await cache.GetOrBuildAsync(a, Build);
        builds.Should().Be(3);
        await cache.GetOrBuildAsync(b, Build);
        builds.Should().Be(4);

        await cache.GetOrBuildAsync(c, Build);
        builds.Should().Be(5);
        time.Advance(TimeSpan.FromMinutes(2));
        await cache.GetOrBuildAsync(c, Build);
        builds.Should().Be(6);
        FluentActions.Invoking(() => new BuiltDefinitionCache(time, 0)).Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>T2.2: the registration, and the start-up validation that names what is missing.</summary>
public sealed class StudioRuntimeRegistrationTests
{
    [Fact]
    public async Task The_runtime_supplies_the_agent_source_and_fails_at_start_without_a_reader()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader()));
        await using (var provider = services.BuildServiceProvider())
        {
            provider.GetServices<IAgentDefinitionSource>().Should().ContainSingle().Which.Should().BeOfType<StudioAgentSource>();
            provider.GetRequiredService<IPublishedArtifactReader>().Should().BeOfType<CachingArtifactReader>();
            foreach (var hosted in provider.GetServices<IHostedService>())
            {
                await hosted.StartAsync(CancellationToken.None);
            }
        }

        var without = new ServiceCollection().AddLogging();
        without.AddPrismStudioRuntime(_ => { });
        await using var incomplete = without.BuildServiceProvider();
        await FluentActions.Awaiting(() => incomplete.GetServices<IHostedService>().Single().StartAsync(CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*UsePostgreSqlArtefacts*");
    }

    [Fact]
    public void A_plugin_registers_what_it_adds_and_the_postgresql_reader_is_one_choice()
    {
        var plugin = Substitute.For<Extensions.IStudioPlugin>();
        var services = new ServiceCollection();
        services.AddPrismStudioRuntime(r => r.UsePostgreSqlArtefacts(o => o.CacheBytes = 1024).AddPlugin(plugin));
        plugin.Received(1).Register(Arg.Any<Extensions.StudioPluginBuilder>());
        services.Should().Contain(d => d.ServiceType == typeof(Stores.PostgreSql.PostgreSqlArtifactReader));
    }
}

/// <summary>T2.2, runtime: a core-only plan that exists only as an artefact runs in Prism-Agents with a scripted model, and the run records the
/// plan's version.</summary>
[Trait("Category", "Runtime")]
public sealed class CorePlanRuntimeTests
{
    [Fact]
    public async Task A_core_plan_in_the_store_runs_and_answers()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefact = Plans.Artefact(Plans.Minimal(p => p["model"] = new JsonObject { ["target"] = "scripted/chat" }));
        await using var host = await AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithText("It shipped yesterday."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest
        {
            Agent = artefact.Ref.Name,
            AgentVersion = artefact.Ref.Version,
            Input = [new ChatMessage(ChatRole.User, "Where is my order?")],
        }, ct);

        run.Output.Should().Be("It shipped yesterday.");
        host.Model("chat").Requests.Should().NotBeEmpty();
        var started = run.Events.OfType<Prism.Agents.Events.RunStartedEvent>().Single();
        started.AgentVersion.Should().Be(artefact.Ref.Version);
    }
}

/// <summary>T2.2, runtime: the references of the instructions reach the model with their values, as data after the history.</summary>
[Trait("Category", "Runtime")]
public sealed class InstructionsRuntimeTests
{
    [Fact]
    public async Task The_model_sees_the_bound_values_of_the_instructions()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefact = Plans.Artefact(Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["instructions"] = "Answer the question {{sys.query}} briefly.";
        }));
        await using var host = await AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithText("Yesterday."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);

        await host.RunAsync(new RunRequest
        {
            Agent = artefact.Ref.Name,
            AgentVersion = artefact.Ref.Version,
            Input = [new ChatMessage(ChatRole.User, "When did it ship?")],
        }, ct);

        var request = host.Model("chat").Requests.Single();
        request.Messages.Select(m => m.Text).Should().Contain(t => t.Contains("{{sys.query}} = When did it ship?", StringComparison.Ordinal));
    }
}

/// <summary>T2.6: a pinned name resolves to its one artefact, two under one pinned name to nothing, and an ordinary name without a version to
/// nothing; a delegate's risk and description, and the handoffs with their history rule, reach the definition.</summary>
public sealed class PinnedNameTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static StudioAgentSource Source(params PublishedArtefact[] artefacts) =>
        new(new MemoryReader(artefacts), new AgentPlanBuilders([new AgentPlanBuilderV1([])]), new BuiltDefinitionCache(TimeProvider.System));

    [Fact]
    public async Task A_pinned_name_resolves_to_one_artefact_and_two_resolve_to_none()
    {
        var name = ArtefactNames.Pinned("support--billing", "0a1b2c3d4e5f60718293");
        var one = Plans.Artefact(Plans.Minimal(p => p["name"] = name));
        (await Source(one).FindAsync(name, null, new TenantId("acme"), Ct))!.Version.Should().Be(one.Ref.Version);
        var two = Plans.Artefact(Plans.Minimal(p => { p["name"] = name; p["instructions"] = "Another."; }));
        (await Source(one, two).FindAsync(name, null, new TenantId("acme"), Ct)).Should().BeNull();
        var ordinary = Plans.Artefact(Plans.Minimal());
        (await Source(ordinary).FindAsync(ordinary.Ref.Name, null, new TenantId("acme"), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task The_fixtures_build_with_their_delegates_and_handoffs()
    {
        var supervisor = await new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Fixture("supervisor")), Ct);
        supervisor.Delegates.Select(d => (d.Agent, d.Risk, d.PassConversation)).Should().Equal(
            ("support--billing-p0a1b2c3d4e5f", Prism.Agents.Tools.ToolRisk.ReadOnly, false), ("support--shipping-p1b2c3d4e5f60", Prism.Agents.Tools.ToolRisk.ReadOnly, true));
        supervisor.Delegates[0].Description.Should().Be("Answers questions about invoices.");
        supervisor.Limits.MaxDepth.Should().Be(1);
        supervisor.Limits.MaxAgents.Should().Be(3);
        foreach (var desk in new[] { "a", "b", "c" })
        {
            var definition = await new AgentPlanBuilderV1([]).BuildAsync(Plans.Artefact(Plans.Fixture("triangle-" + desk)), Ct);
            definition.Handoffs.Should().ContainSingle().Which.Should().EndWith("-p2c3d4e5f6071");
            definition.HandoffHistory.Should().Be(HandoffHistory.DropOtherAgentsToolCalls);
        }
    }
}

/// <summary>T2.6, runtime: a supervisor delegates to its pinned child, which runs as a child run; a later artefact of the child's base name is not
/// picked up; a handoff continues the conversation with the plan's history rule.</summary>
[Trait("Category", "Runtime")]
public sealed class OrchestrationRuntimeTests
{
    private static (PublishedArtefact Pinned, string Name) PinnedChild(string baseName, string model, string instructions, string? history = null)
    {
        var child = Plans.Minimal(p =>
        {
            p["name"] = baseName;
            p["model"] = new JsonObject { ["target"] = model };
            p["instructions"] = instructions;
            if (history is not null)
            {
                p["handoffHistory"] = history;
            }
        });
        var name = ArtefactNames.Pinned(baseName, AgentPlanVersion.Of(Plans.Acme, AgentPlanReader.Read(Encoding.UTF8.GetBytes(child.ToJsonString()))));
        child["name"] = name;
        return (Plans.Artefact(child), name);
    }

    [Fact]
    public async Task A_supervisor_runs_the_delegate_it_was_published_with()
    {
        var ct = TestContext.Current.CancellationToken;
        var (child, name) = PinnedChild("support--billing", "scripted/child", "Answer about invoices.");
        var later = Plans.Artefact(Plans.Minimal(p => { p["name"] = "support--billing"; p["model"] = new JsonObject { ["target"] = "scripted/newer" }; }));
        var parent = Plans.Artefact(Plans.Minimal(p =>
        {
            p["name"] = "support--supervisor";
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["delegates"] = new JsonArray(new JsonObject { ["agent"] = name, ["version"] = child.Ref.Version, ["description"] = "Answers questions about invoices.", ["risk"] = "ReadOnly" });
        }));
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithToolCall(DelegateBinding.ToolPrefix + name, new Dictionary<string, object?> { ["task"] = "Is invoice 7 paid?" }),
                ScriptedResponse.WithText("Invoice 7 is paid, says billing."))
            .WithModel("child", ScriptedResponse.WithText("Invoice 7 is paid."))
            .WithModel("newer", ScriptedResponse.WithText("Wrong agent."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(parent, child, later))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = parent.Ref.Name, AgentVersion = parent.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Invoice 7?")] }, ct);

        run.Output.Should().Be("Invoice 7 is paid, says billing.");
        run.ShouldHaveEmitted<Prism.Agents.Events.DelegationCompletedEvent>();
        host.Model("child").Calls.Should().Be(1);
        host.Model("newer").Calls.Should().Be(0);
        host.Model("chat").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("Invoice 7 is paid.");
    }

    [Theory]
    [InlineData("DropHandoffCalls", false)]
    [InlineData("KeepAll", true)]
    public async Task A_handoff_continues_the_conversation_with_the_plans_history_rule(string history, bool keepsTheCall)
    {
        var ct = TestContext.Current.CancellationToken;
        // The rule is the reading agent's: the target's plan says what it sees of the conversation it is handed.
        var (desk, name) = PinnedChild("support--human-desk", "scripted/desk", "You are the human desk.", history);
        var parent = Plans.Artefact(Plans.Minimal(p =>
        {
            p["name"] = "support--front";
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["handoffs"] = new JsonArray(new JsonObject { ["agent"] = name, ["version"] = desk.Ref.Version, ["description"] = "A person of the support team." });
            p["handoffHistory"] = history;
        }));
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithToolCall("handoff_to_" + name), ScriptedResponse.WithText("Today, before six."))
            .WithModel("desk", ScriptedResponse.WithText("A person will call you."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(parent, desk))))
            .BuildAsync(ct);

        var first = await host.Runner.StartAsync(new RunRequest { Agent = parent.Ref.Name, AgentVersion = parent.Ref.Version, Input = [new ChatMessage(ChatRole.User, "I want a person.")] }, ct);
        (await first.WaitAsync(ct)).Output.Should().Be("A person will call you.");
        var events = new List<Prism.Agents.Events.RunEvent>();
        await foreach (var e in first.ReadEventsAsync(0, ct))
        {
            events.Add(e);
        }

        events.OfType<Prism.Agents.Events.HandoffEvent>().Should().ContainSingle();

        // The session's next turn is the agent the request names, which reads the stored conversation, its own handoff call included, through
        // its plan's history rule.
        var second = await host.Runner.StartAsync(new RunRequest
        {
            Agent = parent.Ref.Name,
            AgentVersion = parent.Ref.Version,
            Session = first.Session,
            Input = [new ChatMessage(ChatRole.User, "When?")],
        }, ct);
        var secondResult = await second.WaitAsync(ct);
        secondResult.Output.Should().Be("Today, before six.", secondResult.Error?.Code + " " + secondResult.Error?.Message);
        var seen = host.Model("chat").Requests[^1].Messages;
        seen.Select(m => m.Text).Should().Contain(["I want a person.", "A person will call you.", "When?"]);
        seen.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(c => c.Name.StartsWith("handoff_to_", StringComparison.Ordinal)).Should().Be(keepsTheCall,
            string.Join(" | ", seen.Select(m => m.Role + ":" + string.Join(",", m.Contents.Select(c => c is FunctionCallContent f ? "call " + f.Name : c.GetType().Name)))));
    }
}
