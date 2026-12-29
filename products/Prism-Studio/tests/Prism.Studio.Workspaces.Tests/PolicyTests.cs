using System.Text.Json;
using CsCheck;
using Microsoft.Extensions.Configuration;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T4.4: each rule's combination (L08, section 4.2).</summary>
public sealed class PolicyCombinerTests
{
    [Fact]
    public void A_null_list_narrows_nothing_and_two_lists_keep_what_both_allow()
    {
        var deployment = new DeploymentPolicy { Models = new ModelPolicy { PermittedModels = ["openai/*", "local/llama"] }, Tools = new ToolPolicyRules { AllowedHosts = ["*.example.com"] } };
        var workspace = new WorkspacePolicy { Models = new ModelPolicy { PermittedModels = ["openai/gpt-5", "anthropic/x"] }, Tools = new ToolPolicyRules { AllowedHosts = ["api.example.com", "evil.test"] } };

        var effective = PolicyCombiner.Combine(deployment, workspace, 3);

        effective.Version.Should().Be(3);
        effective.PermittedModels.Should().Equal("openai/gpt-5");
        effective.AllowedHosts.Should().Equal("api.example.com");
        effective.PermittedConnections.Should().BeNull("neither level narrows it");
        PolicyCombiner.Combine(deployment, new WorkspacePolicy(), 0).PermittedModels.Should().Equal("openai/*", "local/llama");
        PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy { Tools = new ToolPolicyRules { AllowedTools = [] } }, 1).AllowedTools.Should().BeEmpty("an empty list is nothing");
    }

    [Fact]
    public void The_risk_is_the_lower_and_the_isolation_the_higher()
    {
        var effective = PolicyCombiner.Combine(
            new DeploymentPolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.StateChanging }, Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.UserSpaceKernel } },
            new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly }, Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.SharedKernel } }, 1);

        effective.MaxRisk.Should().Be(Risks.ReadOnly);
        effective.MinimumIsolation.Should().Be(Isolations.UserSpaceKernel);
        PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy(), 0).MaxRisk.Should().Be(Risks.Destructive);
        PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy(), 0).MinimumIsolation.Should().Be(Isolations.SharedKernel);
    }

    [Fact]
    public void Each_limit_is_the_lower_and_a_null_is_no_limit()
    {
        var effective = PolicyCombiner.Combine(
            new DeploymentPolicy { LimitCeiling = new LimitSettings { MaxSteps = 50, MaxCost = 10m }, Sandbox = new SandboxPolicyRules { WidestLimits = new SandboxLimitSettings { MemoryBytes = 1024 } } },
            new WorkspacePolicy { LimitCeiling = new LimitSettings { MaxSteps = 80, MaxTokens = 1000 }, Sandbox = new SandboxPolicyRules { WidestLimits = new SandboxLimitSettings { MemoryBytes = 512, Processors = 2 } } }, 1);

        effective.LimitCeiling.Should().BeEquivalentTo(new LimitSettings { MaxSteps = 50, MaxCost = 10m, MaxTokens = 1000 });
        effective.WidestLimits.Should().BeEquivalentTo(new SandboxLimitSettings { MemoryBytes = 512, Processors = 2 });
    }

    [Fact]
    public void Approvals_take_the_floor_the_larger_quorum_and_the_shorter_expiry()
    {
        var effective = PolicyCombiner.Combine(
            new DeploymentPolicy { Approvals = new ApprovalRules { ByRisk = new Dictionary<string, ApprovalRule> { [Risks.Destructive] = new(true) { ExpiresAfter = TimeSpan.FromHours(4) } } } },
            new WorkspacePolicy
            {
                Approvals = new ApprovalRules
                {
                    ByRisk = new Dictionary<string, ApprovalRule>
                    {
                        [Risks.Destructive] = new(false) { RequireApprovers = 2, AssignTo = ["group:ops"], OnExpiry = "approve" },
                        [Risks.StateChanging] = new(true),
                    },
                },
            }, 1);

        effective.Approvals[Risks.Destructive].Should().BeEquivalentTo(new ApprovalRule(true) { RequireApprovers = 2, ExpiresAfter = TimeSpan.FromHours(4), AssignTo = ["group:ops"], OnExpiry = "reject" });
        effective.Approvals[Risks.StateChanging].Required.Should().BeTrue();
        effective.Approvals.Should().NotContainKey(Risks.ReadOnly);
    }

    [Fact]
    public void Booleans_that_allow_need_both_levels()
    {
        PolicyCombiner.Combine(new DeploymentPolicy { AllowContentCapture = false }, new WorkspacePolicy { CaptureContent = true }, 1).CaptureContent.Should().BeFalse();
        PolicyCombiner.Combine(new DeploymentPolicy { AllowContentCapture = true }, new WorkspacePolicy { CaptureContent = true }, 1).CaptureContent.Should().BeTrue();
        PolicyCombiner.Combine(new DeploymentPolicy { Sandbox = new SandboxPolicyRules { Allowed = false } }, new WorkspacePolicy(), 1).SandboxAllowed.Should().BeFalse();
        PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy { Context = new ContextPolicy { Allowed = false } }, 1).ContextAllowed.Should().BeFalse();
        PolicyCombiner.Combine(new DeploymentPolicy { AllowAnonymousApps = false }, new WorkspacePolicy(), 1).AllowAnonymousApps.Should().BeFalse();
    }

    [Fact]
    public void A_workspace_policy_wider_than_the_deployment_is_named_rule_by_rule()
    {
        var deployment = new DeploymentPolicy
        {
            Models = new ModelPolicy { PermittedModels = ["openai/*"] },
            Tools = new ToolPolicyRules { MaxRisk = Risks.StateChanging },
            Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.VirtualMachine, Allowed = false },
            LimitCeiling = new LimitSettings { MaxSteps = 10 },
            Approvals = new ApprovalRules { ByRisk = new Dictionary<string, ApprovalRule> { [Risks.Destructive] = new(true) { RequireApprovers = 2 } } },
        };
        var workspace = new WorkspacePolicy
        {
            Models = new ModelPolicy { PermittedModels = ["openai/gpt-5", "local/llama"] },
            Tools = new ToolPolicyRules { MaxRisk = Risks.Destructive },
            Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.SharedKernel, Allowed = true },
            LimitCeiling = new LimitSettings { MaxSteps = 20 },
            Approvals = new ApprovalRules { ByRisk = new Dictionary<string, ApprovalRule> { [Risks.Destructive] = new(false) } },
            CaptureContent = true,
        };

        PolicyCombiner.Exceeds(deployment, workspace).Select(e => e.Rule).Should().BeEquivalentTo(
            "models.permittedModels", "tools.maxRisk", "sandbox.allowed", "sandbox.minimumIsolation", "limitCeiling.maxSteps",
            "approvals.Destructive.required", "approvals.Destructive.requireApprovers", "captureContent");
        PolicyCombiner.Exceeds(deployment, workspace).Single(e => e.Rule == "models.permittedModels").Asked.Should().Be("local/llama");
        PolicyCombiner.Exceeds(deployment, new WorkspacePolicy()).Should().BeEmpty("a policy that narrows nothing inherits the deployment's");
    }
}

/// <summary>T4.4: for any pair of policies, nothing the combination allows is forbidden by the deployment's (L08, section 4.2).</summary>
public sealed class PolicyMonotonicityTests
{
    private static readonly string[] Words = ["a", "b", "c/x", "c/y", "c/*", "d.example", "*.example", "x.example"];

    private static readonly Gen<IReadOnlyList<string>?> List = Gen.Select(Gen.Bool, Gen.Int[0, Words.Length - 1].Array[0, 4])
        .Select((none, ix) => none ? null : (IReadOnlyList<string>?)ix.Select(i => Words[i]).Distinct().ToList());

    private static readonly Gen<string?> Risk = Gen.Int[-1, 2].Select(i => i < 0 ? null : Risks.All[i]);

    private static readonly Gen<string?> Isolation = Gen.Int[-1, 2].Select(i => i < 0 ? null : Isolations.All[i]);

    private static readonly Gen<int?> Limit = Gen.Int[0, 100].Select(i => i == 0 ? null : (int?)i);

    private static readonly Gen<bool?> Flag = Gen.Int[0, 2].Select(i => i switch { 0 => (bool?)null, 1 => false, _ => true });

    private static readonly Gen<ApprovalRules> Approvals = Gen.Select(Gen.Bool, Gen.Int[1, 3], Gen.Int[1, 48], Gen.Bool)
        .Select((required, quorum, hours, present) => present
            ? new ApprovalRules { ByRisk = new Dictionary<string, ApprovalRule> { [Risks.Destructive] = new(required) { RequireApprovers = quorum, ExpiresAfter = TimeSpan.FromHours(hours) } } }
            : new ApprovalRules());

    private static readonly Gen<DeploymentPolicy> Deployments = Gen.Select(List, List, Risk, List, List, Isolation, Limit, Flag)
        .Select(Gen.Select(Flag, Gen.Bool, Approvals, List))
        .Select(p =>
        {
            var ((models, connections, risk, tools, hosts, isolation, steps, sandbox), (context, capture, approvals, bindings)) = p;
            return new DeploymentPolicy
            {
                Models = new ModelPolicy { PermittedModels = models, PermittedConnections = connections },
                Tools = new ToolPolicyRules { MaxRisk = risk, AllowedTools = tools, AllowedHosts = hosts },
                Sandbox = new SandboxPolicyRules { MinimumIsolation = isolation, Allowed = sandbox },
                LimitCeiling = new LimitSettings { MaxSteps = steps },
                Context = new ContextPolicy { Allowed = context, AllowedBindings = bindings },
                AllowContentCapture = capture,
                Approvals = approvals,
            };
        });

    private static readonly Gen<WorkspacePolicy> Workspaces = Gen.Select(List, List, Risk, List, List, Isolation, Limit, Flag)
        .Select(Gen.Select(Flag, Gen.Bool, Approvals, List))
        .Select(p =>
        {
            var ((models, connections, risk, tools, hosts, isolation, steps, sandbox), (context, capture, approvals, bindings)) = p;
            return new WorkspacePolicy
            {
                Models = new ModelPolicy { PermittedModels = models, PermittedConnections = connections },
                Tools = new ToolPolicyRules { MaxRisk = risk, AllowedTools = tools, AllowedHosts = hosts },
                Sandbox = new SandboxPolicyRules { MinimumIsolation = isolation, Allowed = sandbox },
                LimitCeiling = new LimitSettings { MaxSteps = steps },
                Context = new ContextPolicy { Allowed = context, AllowedBindings = bindings },
                CaptureContent = capture,
                Approvals = approvals,
            };
        });

    [Fact]
    public void Nothing_the_combination_allows_is_forbidden_by_the_deployment() =>
        Gen.Select(Deployments, Workspaces).Sample((d, w) =>
        {
            var e = PolicyCombiner.Combine(d, w, 1);
            foreach (var probe in Words.Concat(["c/z", "q.example", "z"]))
            {
                Within(d.Models.PermittedModels, e.PermittedModels, probe).Should().BeTrue();
                Within(d.Models.PermittedConnections, e.PermittedConnections, probe).Should().BeTrue();
                Within(d.Tools.AllowedTools, e.AllowedTools, probe).Should().BeTrue();
                Within(d.Tools.AllowedHosts, e.AllowedHosts, probe).Should().BeTrue();
                Within(d.Context.AllowedBindings, e.AllowedBindings, probe).Should().BeTrue();
            }

            if (d.Tools.MaxRisk is { } risk)
            {
                Risks.Rank(e.MaxRisk).Should().BeLessThanOrEqualTo(Risks.Rank(risk));
            }

            if (d.Sandbox.MinimumIsolation is { } isolation)
            {
                Isolations.Rank(e.MinimumIsolation).Should().BeGreaterThanOrEqualTo(Isolations.Rank(isolation));
            }

            if (d.LimitCeiling.MaxSteps is { } steps)
            {
                e.LimitCeiling.MaxSteps.Should().NotBeNull().And.BeLessThanOrEqualTo(steps);
            }

            (!e.SandboxAllowed || d.Sandbox.Allowed != false).Should().BeTrue();
            (!e.ContextAllowed || d.Context.Allowed != false).Should().BeTrue();
            (!e.CaptureContent || d.AllowContentCapture).Should().BeTrue();
            if (d.Approvals.ByRisk.TryGetValue(Risks.Destructive, out var floor))
            {
                var rule = e.Approvals[Risks.Destructive];
                (rule.Required || !floor.Required).Should().BeTrue();
                rule.RequireApprovers.Should().BeGreaterThanOrEqualTo(floor.RequireApprovers);
                rule.ExpiresAfter.Should().BeLessThanOrEqualTo(floor.ExpiresAfter);
            }
        });

    [Fact]
    public void A_workspace_policy_that_fits_combines_to_itself_where_it_narrows() =>
        Gen.Select(Deployments, Workspaces).Sample((d, w) =>
        {
            if (PolicyCombiner.Exceeds(d, w).Count > 0 || w.Tools.MaxRisk is null)
            {
                return;
            }

            PolicyCombiner.Combine(d, w, 1).MaxRisk.Should().Be(w.Tools.MaxRisk);
        });

    private static bool Within(IReadOnlyList<string>? deployment, IReadOnlyList<string>? effective, string probe) =>
        !Patterns.Allows(effective, probe) || Patterns.Allows(deployment, probe);
}

/// <summary>T4.4: one plan for each rule, which breaks exactly that rule (L08, section 4.3).</summary>
public sealed class PolicyCheckTests
{
    private static readonly JsonElement Schema = JsonElement.Parse("""{"type":"object","properties":{}}""");

    private static ToolPlan Tool(string name, string risk, string kind = "builtin", string? url = null) => new(name, "h")
    {
        Source = new ToolSourcePlan(kind) { Settings = url is null ? PlanJson.EmptyObject : JsonElement.Parse($$"""{"method":"GET","url":"{{url}}"}""") },
        Descriptor = new ToolDescriptorPlan { Name = name, Description = "d", ParameterSchema = Schema, Risk = risk },
    };

    private static readonly AgentPlan Clean = new()
    {
        Name = "support--triage",
        Instructions = "Help.",
        Model = new ModelPlan("openai/gpt-5") { Fallbacks = ["openai/gpt-5-mini"] },
        Limits = new LimitSettings { MaxSteps = 10 },
        Tools = [Tool("lookup", Risks.ReadOnly, "http", "https://api.example.com/orders/{id}")],
        Sandbox = new SandboxPlan("small", "h") { Isolation = Isolations.UserSpaceKernel, Limits = JsonElement.Parse("""{"memoryBytes":256}""") },
        Context = [new ContextBindingPlan("knowledge", "main")],
    };

    private static readonly EffectivePolicy Strict = new(4)
    {
        PermittedConnections = ["openai"],
        PermittedModels = ["openai/*"],
        MaxRisk = Risks.StateChanging,
        AllowedTools = ["lookup", "cancel"],
        AllowedHosts = ["*.example.com"],
        MinimumIsolation = Isolations.UserSpaceKernel,
        WidestLimits = new SandboxLimitSettings { MemoryBytes = 512 },
        LimitCeiling = new LimitSettings { MaxSteps = 20 },
        AllowedBindings = ["main"],
    };

    [Fact]
    public void A_plan_within_the_policy_has_no_findings() => PolicyCheck.Check(Clean, Strict).Should().BeEmpty();

    public static TheoryData<string, string> Breaches() => new()
    {
        { "connection", PolicyCheck.ConnectionNotPermitted },
        { "model", PolicyCheck.ModelNotPermitted },
        { "risk", PolicyCheck.ToolRiskExceeds },
        { "delegate", PolicyCheck.ToolRiskExceeds },
        { "tool", PolicyCheck.ToolNotAllowed },
        { "host", PolicyCheck.ToolHostNotAllowed },
        { "sandbox", PolicyCheck.SandboxNotAllowed },
        { "isolation", PolicyCheck.SandboxIsolationBelow },
        { "sandboxLimit", PolicyCheck.SandboxLimitExceeds },
        { "limit", PolicyCheck.LimitExceedsCeiling },
        { "context", PolicyCheck.ContextNotAllowed },
        { "binding", PolicyCheck.ContextBindingNotAllowed },
    };

    [Theory]
    [MemberData(nameof(Breaches))]
    public void A_plan_that_breaks_one_rule_has_exactly_that_finding(string breach, string code)
    {
        var (plan, policy) = breach switch
        {
            "connection" => (Clean with { Model = new ModelPlan("local/llama") }, Strict),
            "model" => (Clean with { Model = new ModelPlan("openai/gpt-5") }, Strict with { PermittedModels = ["openai/gpt-5-mini"] }),
            "risk" => (Clean with { Tools = [Tool("cancel", Risks.Destructive)] }, Strict),
            "delegate" => (Clean with { Delegates = [new DelegatePlan("billing", "v1", "d", Risks.Destructive)] }, Strict),
            "tool" => (Clean with { Tools = [.. Clean.Tools, Tool("refund", Risks.ReadOnly)] }, Strict),
            "host" => (Clean with { Tools = [Tool("lookup", Risks.ReadOnly, "http", "https://evil.test/{id}")] }, Strict),
            "sandbox" => (Clean, Strict with { SandboxAllowed = false }),
            "isolation" => (Clean with { Sandbox = Clean.Sandbox! with { Isolation = Isolations.SharedKernel } }, Strict),
            "sandboxLimit" => (Clean with { Sandbox = Clean.Sandbox! with { Limits = JsonElement.Parse("""{"memoryBytes":1024}""") } }, Strict),
            "limit" => (Clean with { Limits = new LimitSettings { MaxSteps = 50 } }, Strict),
            "context" => (Clean, Strict with { ContextAllowed = false }),
            "binding" => (Clean with { Context = [new ContextBindingPlan("knowledge", "hr")] }, Strict),
            _ => throw new ArgumentOutOfRangeException(nameof(breach)),
        };

        var findings = PolicyCheck.Check(plan, policy);

        findings.Should().ContainSingle().Which.Code.Should().Be(code);
        findings[0].Severity.Should().Be(FindingSeverity.Error);
        findings[0].Arguments.Should().ContainKey("rule");
    }

    [Fact]
    public void A_finding_carries_the_rule_and_its_values()
    {
        var finding = PolicyCheck.Check(Clean with { Tools = [Tool("cancel", Risks.Destructive)] }, Strict).Single();

        finding.Arguments.Should().Contain(new KeyValuePair<string, string>("rule", "tools.maxRisk"))
            .And.Contain(new KeyValuePair<string, string>("allowed", Risks.StateChanging))
            .And.Contain(new KeyValuePair<string, string>("risk", Risks.Destructive))
            .And.Contain(new KeyValuePair<string, string>("tool", "cancel"));
        finding.Pointer.Should().Be("/tools/0/descriptor/risk");
    }

    [Fact]
    public void A_route_or_a_default_is_left_to_the_gateway() =>
        PolicyCheck.Check(Clean with { Model = new ModelPlan("route:fast") { Fallbacks = ["default:chat"] } }, Strict with { PermittedConnections = [] }).Should().BeEmpty();

    [Fact]
    public void A_tool_whose_calls_wait_for_approval_is_told_for_information()
    {
        var finding = PolicyCheck.Check(Clean, Strict with { Approvals = new Dictionary<string, ApprovalRule> { [Risks.ReadOnly] = new(true) } }).Single();

        finding.Code.Should().Be(PolicyCheck.ApprovalRequired);
        finding.Severity.Should().Be(FindingSeverity.Info);
    }
}

/// <summary>T4.4: the deployment's policy is read and validated at start-up, each problem naming its key.</summary>
public sealed class DeploymentPolicyReadTests
{
    [Fact]
    public void An_absent_section_is_the_default_policy()
    {
        var (policy, problems) = PolicyValidation.Read(new ConfigurationBuilder().Build());

        problems.Should().BeEmpty();
        policy.Should().BeEquivalentTo(new DeploymentPolicy());
    }

    [Fact]
    public void The_section_binds_lists_limits_and_approvals()
    {
        var (policy, problems) = PolicyValidation.Read(Config(new()
        {
            ["Prism:Studio:Policy:Tools:MaxRisk"] = "StateChanging",
            ["Prism:Studio:Policy:Models:PermittedModels:0"] = "openai/*",
            ["Prism:Studio:Policy:LimitCeiling:MaxSteps"] = "40",
            ["Prism:Studio:Policy:Approvals:ByRisk:Destructive:Required"] = "true",
            ["Prism:Studio:Policy:Approvals:ByRisk:Destructive:ExpiresAfter"] = "04:00:00",
            ["Prism:Studio:Policy:AllowContentCapture"] = "true",
        }));

        problems.Should().BeEmpty();
        policy.Tools.MaxRisk.Should().Be(Risks.StateChanging);
        policy.Models.PermittedModels.Should().Equal("openai/*");
        policy.LimitCeiling.MaxSteps.Should().Be(40);
        policy.Approvals.ByRisk[Risks.Destructive].Should().BeEquivalentTo(new ApprovalRule(true) { ExpiresAfter = TimeSpan.FromHours(4) });
        policy.AllowContentCapture.Should().BeTrue();
    }

    [Fact]
    public void Each_problem_names_its_key()
    {
        var (_, problems) = PolicyValidation.Read(Config(new()
        {
            ["Prism:Studio:Policy:Tools:MaxRisk"] = "Dangerous",
            ["Prism:Studio:Policy:Sandbox:MinimumIsolation"] = "Paper",
            ["Prism:Studio:Policy:LimitCeiling:MaxSteps"] = "0",
        }));

        problems.Should().HaveCount(3);
        problems.Should().Contain(p => p.Contains("Prism:Studio:Policy:Tools:MaxRisk", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("Prism:Studio:Policy:Sandbox:MinimumIsolation", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("Prism:Studio:Policy:LimitCeiling:MaxSteps", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unknown_key_is_a_problem() =>
        PolicyValidation.Read(Config(new() { ["Prism:Studio:Policy:Tools:MaxRsk"] = "ReadOnly" })).Problems.Should().ContainSingle();

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
