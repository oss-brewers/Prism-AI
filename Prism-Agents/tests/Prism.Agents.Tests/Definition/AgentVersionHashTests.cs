using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Definition;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.2: the configuration hash and the version derived from it (design 04, section 2.1; AGT-16).</summary>
[Trait("Category", "Unit")]
public sealed class AgentVersionHashTests
{
    // The definition of the snapshot: every hashed member set, so that a change of the canonical form of any of them shows.
    internal static AgentDefinition Reference() => new AgentBuilder("support")
        .WithInstructions("You resolve order problems. Be brief, and never promise a refund you have not made.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithFallback("openai/gpt-5")
        .WithParameters(p => p with
        {
            Temperature = 0.2f,
            TopP = 0.95f,
            MaxOutputTokens = 800,
            Seed = 7,
            ReasoningEffort = "low",
            StopSequences = ["END"],
            Additional = new Dictionary<string, JsonElement> { ["top_k"] = JsonElement.Parse("40") }
        })
        .AddTool(Agents.WithSchema("find_order", """{"type":"object","required":["number"],"properties":{"number":{"type":"string","description":"The order number."}}}"""), ToolRisk.ReadOnly)
        .AddTool(Agents.WithSchema("refund_order", """{"properties":{"amount":{"type":"number"},"number":{"type":"string"}},"type":"object"}"""), ToolRisk.Destructive)
        .RequireApproval(rule => rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads").ExpiresAfter(TimeSpan.FromHours(4)))
        .WithLimits(limits => limits with { MaxSteps = 12, MaxCost = 1.5m })
        .WithOutput("resolution", JsonElement.Parse("""{"type":"object","properties":{"summary":{"type":"string"}}}"""), OutputMode.Native)
        .Build();

    [Fact]
    public void The_hash_is_stable_across_processes_and_platforms()
    {
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "agent-config-hash.txt")).Trim();
        var canonical = AgentConfigurationHasher.CanonicalForm(Reference()).GetRawText();
        var expectedCanonical = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "agent-config-canonical.json")).Trim();
        if (!string.Equals(canonical, expectedCanonical, StringComparison.Ordinal))
        {
            // What the build produced, beside the test's output, for a reviewer to compare and, on purpose, to commit as the new snapshot.
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "agent-config-canonical.received.json"), canonical);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "agent-config-hash.received.txt"), AgentConfigurationHasher.ComputeHash(Reference()));
        }

        canonical.Should().Be(expectedCanonical, "the canonical form is a contract: a change of it is a change of every derived version");
        AgentConfigurationHasher.ComputeHash(Reference()).Should().Be(expected);
    }

    public static TheoryData<string> HashedMembers() =>
    [
        "name", "instructions", "model", "fallback", "temperature", "additional", "tool description", "tool schema", "tool risk", "tool added",
        "approval approver", "approval risk", "output schema", "output mode", "limit", "cost limit", "context provider",
    ];

    [Theory]
    [MemberData(nameof(HashedMembers))]
    public void Each_hashed_member_changes_the_hash(string member)
    {
        var reference = Reference();
        var tool = reference.Tools[0];
        var changed = member switch
        {
            "name" => reference with { Name = "billing" },
            "instructions" => reference with { Instructions = "You resolve order problems." },
            "model" => reference with { Model = new ModelRef("anthropic", "claude-opus-5-5") },
            "fallback" => reference with { FallbackModels = [] },
            "temperature" => reference with { Parameters = reference.Parameters with { Temperature = 0.3f } },
            "additional" => reference with { Parameters = reference.Parameters with { Additional = new Dictionary<string, JsonElement>() } },
            "tool description" => reference with { Tools = [tool with { Descriptor = tool.Descriptor with { Description = "Finds." } }, reference.Tools[1]] },
            "tool schema" => reference with { Tools = [tool with { Descriptor = tool.Descriptor with { ParameterSchema = JsonElement.Parse("""{"type":"object"}""") } }, reference.Tools[1]] },
            "tool risk" => reference with { Tools = [tool with { Descriptor = tool.Descriptor with { Risk = ToolRisk.StateChanging } }, reference.Tools[1]] },
            "tool added" => reference with { Tools = [.. reference.Tools, new ToolBinding(Agents.FindOrder, tool.Descriptor with { Name = "find_order_2" })] },
            "approval approver" => reference with { Approvals = new ApprovalPolicy { Rules = [reference.Approvals.Rules[0] with { Approvers = ["user:ana"] }] } },
            "approval risk" => reference with { Approvals = new ApprovalPolicy { Rules = [reference.Approvals.Rules[0] with { MinimumRisk = ToolRisk.StateChanging }] } },
            "output schema" => reference with { Output = reference.Output! with { Schema = JsonElement.Parse("""{"type":"object"}""") } },
            "output mode" => reference with { Output = reference.Output! with { Mode = OutputMode.Validated } },
            "limit" => reference with { Limits = reference.Limits with { MaxSteps = 13 } },
            "cost limit" => reference with { Limits = reference.Limits with { MaxCost = null } },
            _ => reference with { Context = new ContextOptions { Providers = [new NoContext()] } },
        };

        AgentConfigurationHasher.ComputeHash(changed).Should().NotBe(AgentConfigurationHasher.ComputeHash(reference), member);
        AgentConfigurationHasher.VersionOf(changed).Should().NotBe(AgentConfigurationHasher.VersionOf(reference), "a changed definition gets a new version with no code change");
    }

    [Fact]
    public void A_member_that_is_not_hashed_does_not_change_it()
    {
        var reference = Reference();
        var hash = AgentConfigurationHasher.ComputeHash(reference);
        var tool = reference.Tools[0];
        AgentConfigurationHasher.ComputeHash(reference with { Description = "For people only." }).Should().Be(hash);
        AgentConfigurationHasher.ComputeHash(reference with { Version = "9" }).Should().Be(hash);
        AgentConfigurationHasher.ComputeHash(reference with { Tools = [tool with { Descriptor = tool.Descriptor with { Timeout = TimeSpan.FromSeconds(5) } }, reference.Tools[1]] })
            .Should().Be(hash, "a tool's timeout is not among the members design 04, section 2.1 hashes");
        AgentConfigurationHasher.ComputeHash(reference with { Tools = [tool with { Function = Agents.FindOrder }, reference.Tools[1]] }).Should().Be(hash, "code is not hashed");
    }

    [Fact]
    public void The_order_of_tools_and_of_schema_keys_does_not_matter()
    {
        var reference = Reference();
        var reordered = reference with { Tools = [reference.Tools[1], reference.Tools[0]] };
        AgentConfigurationHasher.ComputeHash(reordered).Should().Be(AgentConfigurationHasher.ComputeHash(reference));
        var tool = reference.Tools[1];
        var keysMoved = reference with
        {
            Tools = [reference.Tools[0], tool with { Descriptor = tool.Descriptor with
            { ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{"number":{"type":"string"},"amount":{"type":"number"}}}""") } }]
        };
        AgentConfigurationHasher.ComputeHash(keysMoved).Should().Be(AgentConfigurationHasher.ComputeHash(reference));
    }

    [Fact]
    public void The_version_defaults_to_the_hash_when_none_is_given()
    {
        var reference = Reference();
        var descriptor = AgentConfigurationHasher.Describe(reference);
        descriptor.Version.Should().Be("h" + descriptor.ConfigHash[..12]);
        descriptor.ConfigHash.Should().MatchRegex("^[0-9a-f]{64}$");
        AgentConfigurationHasher.Describe(reference with { Version = "2026.12" }).Version.Should().Be("2026.12");
    }

    [Fact]
    public async Task An_explicit_version_with_a_changed_hash_is_reported_as_a_conflict()
    {
        var versions = new InMemoryAgentVersionStore();
        using (var first = Host(versions, "You resolve order problems."))
        {
            await first.StartAsync(TestContext.Current.CancellationToken);
            await first.StopAsync(TestContext.Current.CancellationToken);
        }

        using (var same = Host(versions, "You resolve order problems."))
        {
            await same.StartAsync(TestContext.Current.CancellationToken);
            await same.StopAsync(TestContext.Current.CancellationToken);
        }

        using var changed = Host(versions, "You resolve order problems, politely.");
        var start = () => changed.StartAsync(TestContext.Current.CancellationToken);
        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.AgentVersionConflict, "Version"));
        (await versions.ListAsync("support", TestContext.Current.CancellationToken)).Should().ContainSingle().Which.Version.Should().Be("1");
    }

    private static IHost Host(InMemoryAgentVersionStore versions, string instructions)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddSingleton<IAgentVersionStore>(versions);
        builder.Services.AddSingleton(NSubstitute.Substitute.For<IModelGateway>()); // a host with agents needs Prism Gateway (WP-1.4)
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant())
            .AddAgent("support", a => a.WithVersion("1").WithInstructions(instructions).UseModel("scripted/helper"));
        return builder.Build();
    }

    private sealed class NoContext : Microsoft.Agents.AI.AIContextProvider
    {
        protected override ValueTask<Microsoft.Agents.AI.AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Microsoft.Agents.AI.AIContext());
    }
}
