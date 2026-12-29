using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NSubstitute;
using Prism.Agents;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Hosting;
using Prism.Gateway.Management;
using Prism.Studio.Canvas;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>A component's exception becomes Studio's by the table of L06, section 4.</summary>
public sealed class ErrorTranslationTests
{
    [Fact]
    public void A_refusal_of_either_component_is_a_component_refusal_with_the_permission()
    {
        foreach (var (exception, permission) in new (Exception, string)[]
                 {
                     (new GatewayForbiddenException("gateway.settings.write"), "gateway.settings.write"),
                     (new PermissionDeniedException("runs.start"), "runs.start"),
                 })
        {
            var translated = PlaneErrors.Translate("prism-x", exception);
            translated!.Error.Code.Should().Be(StudioErrors.AuthComponentRefused);
            translated.Error.Kind.Should().Be(ErrorKind.Forbidden);
            translated.Error.Details.Should().Contain("permission", permission).And.Contain("component", "prism-x");
            translated.InnerException.Should().BeSameAs(exception);
        }
    }

    [Fact]
    public void A_stale_version_of_either_component_is_a_conflict()
    {
        PlaneErrors.Translate("g", new GatewayConfigurationException("stale", PlaneErrors.VersionConflict)).Should().BeOfType<PlaneConflictException>()
            .Which.Error.Code.Should().Be(StudioErrors.PlaneVersionConflict);
        PlaneErrors.Translate("a", new AgentException(new AgentError(PlaneErrors.VersionConflict, Agents.ErrorKind.Conflict, "stale", false)))
            .Should().BeOfType<PlaneConflictException>();
    }

    [Fact]
    public void Settings_wider_than_the_deployment_are_studios_policy_error()
    {
        PlaneErrors.Translate("g", new GatewayConfigurationException("wide", PlaneErrors.ExceedsDeployment))!.Error.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);
        PlaneErrors.Translate("a", new AgentException(new AgentError(PlaneErrors.ExceedsDeployment, Agents.ErrorKind.Validation, "wide", false)))!
            .Error.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);
    }

    [Fact]
    public void Invalid_settings_carry_their_errors_as_fields()
    {
        var translated = PlaneErrors.Translate("g", new GatewayConfigurationException(["one", "two"]))!;
        translated.Error.Kind.Should().Be(ErrorKind.Unprocessable);
        translated.Error.Fields.Select(f => f.Message).Should().Equal("one", "two");
    }

    [Fact]
    public void A_model_failure_keeps_its_code_and_retryability_and_gets_a_kind()
    {
        var quota = new QuotaExceededException(QuotaKind.TokensPerDay, 10, 11, DateTimeOffset.UnixEpoch, TimeSpan.FromHours(1));
        var translated = PlaneErrors.Translate("g", quota)!;
        translated.Error.Code.Should().Be(quota.Code);
        translated.Error.Kind.Should().Be(ErrorKind.Limit);
        translated.Error.Retryable.Should().Be(quota.Retryable);
        PlaneErrors.Translate("g", new ModelUnknownException("model.unknown", "no"))!.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public void An_agent_failure_keeps_its_code_and_maps_its_kind()
    {
        foreach (var (kind, expected) in new[]
                 {
                     (Agents.ErrorKind.Validation, ErrorKind.Validation), (Agents.ErrorKind.NotFound, ErrorKind.NotFound),
                     (Agents.ErrorKind.PolicyDenied, ErrorKind.Forbidden), (Agents.ErrorKind.LimitExceeded, ErrorKind.Limit),
                     (Agents.ErrorKind.DependencyFailed, ErrorKind.Unavailable), (Agents.ErrorKind.Unexpected, ErrorKind.Unexpected),
                 })
        {
            var translated = PlaneErrors.Translate("a", new AgentException(new AgentError("run.x", kind, "m", Retryable: true)))!;
            translated.Error.Code.Should().Be("run.x");
            translated.Error.Kind.Should().Be(expected);
            translated.Error.Retryable.Should().BeTrue();
        }
    }

    [Fact]
    public void A_component_that_does_not_answer_is_unavailable_and_retryable()
    {
        var translated = PlaneErrors.Translate("g", new TimeoutException())!;
        translated.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
        translated.Error.Retryable.Should().BeTrue();
    }

    [Fact]
    public void What_is_not_a_component_failure_passes_through()
    {
        PlaneErrors.Translate("g", new InvalidOperationException()).Should().BeNull();
        PlaneErrors.Translate("g", new OperationCanceledException()).Should().BeNull();
        PlaneErrors.Translate("g", new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "x"))).Should().BeNull();
    }

    [Fact]
    public async Task A_call_and_a_stream_translate_what_they_throw()
    {
        await FluentActions.Awaiting(async () => await PlaneErrors.Call<int>("g", () => throw new GatewayForbiddenException("p")))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        await FluentActions.Awaiting(async () => await PlaneErrors.Call("g", () => throw new InvalidOperationException()))
            .Should().ThrowAsync<InvalidOperationException>();

        var read = new List<int>();
        var stream = PlaneErrors.Stream("a", Failing(), TestContext.Current.CancellationToken);
        await FluentActions.Awaiting(async () =>
        {
            await foreach (var item in stream)
            {
                read.Add(item);
            }
        }).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        read.Should().Equal(1, 2);
    }

    private static async IAsyncEnumerable<int> Failing()
    {
        yield return 1;
        await Task.Yield();
        yield return 2;
        throw new PermissionDeniedException("runs.read");
    }
}

/// <summary>The one parser of a model target.</summary>
public sealed class ModelTargetTests
{
    [Fact]
    public void The_three_forms_parse()
    {
        ModelTargets.Parse("route:fast").Should().Be(new ModelTarget.Route("fast"));
        ModelTargets.Parse("default:embedding").Should().Be(new ModelTarget.Default(ModelKind.Embedding));
        ModelTargets.Parse("openai/gpt").Should().Be(new ModelTarget.Model(new ModelRef("openai", "gpt")));
    }

    [Theory]
    [InlineData("route:")]
    [InlineData("default:speech")]
    [InlineData("gpt")]
    [InlineData("")]
    public void Anything_else_is_a_bad_target(string target) =>
        FluentActions.Invoking(() => ModelTargets.Parse(target)).Should().Throw<PlaneException>().Which.Error.Code.Should().Be(StudioErrors.ModelBadTarget);
}

/// <summary>The settings documents are written whole: what Studio does not project is kept (L06, section 5).</summary>
public sealed class SettingsMappingTests
{
    private static readonly ModelSettings Model = new()
    {
        Connections = new Dictionary<string, ModelConnection>
        {
            ["openai"] = new() { Provider = "openai", Endpoint = new Uri("https://api.example/"), Secret = "openai-key", Settings = new Dictionary<string, string> { ["org"] = "x" } },
        },
        PermittedConnections = ["openai"],
        PermittedModels = ["openai/*"],
        Routes = new Dictionary<string, IReadOnlyList<string>> { ["fast"] = ["openai/mini", "openai/gpt"] },
        Defaults = new Dictionary<string, string> { ["chat"] = "openai/gpt" },
        RateLimits = new Dictionary<string, ModelRateLimit> { ["openai"] = new(60, 100_000) },
        Quotas = new ModelQuotaLimits { TokensPerDay = 4, CostPerMonth = 20m },
        CaptureContent = true,
        RetentionDays = 30,
    };

    [Fact]
    public void Model_settings_round_trip_with_the_workspace_cap()
    {
        var current = TenantModelSettings.Empty with { Quotas = new TenantQuotas { TokensPerDay = 5 } };
        var written = InProcessModelPlane.ToGateway(Model, current);
        written.Quotas.Should().Be(new TenantQuotas { TokensPerDay = 4, CostPerMonth = 20m }, "the cap is the workspace's, edited in Studio (T8.1)");
        written.Connections["openai"].Credential.Should().Be(new SecretReference("openai-key"));
        written.Defaults[ModelKind.Chat].Should().Be(new ModelRef("openai", "gpt"));

        var back = InProcessModelPlane.ToStudio(written);
        back.Should().BeEquivalentTo(Model);
    }

    [Fact]
    public void Agent_settings_round_trip_and_keep_what_studio_does_not_show()
    {
        var current = new TenantSettings
        {
            LifecycleDeliveries = new LifecycleDeliverySettings { Url = new Uri("https://hooks.example/"), SigningSecret = "hook-secret" },
            Sandbox = new SandboxPolicy { Limits = SandboxLimits.Default with { CpuTime = TimeSpan.FromSeconds(7) } },
        };
        var settings = new AgentTenantSettings
        {
            LimitCeiling = new LimitSettings { MaxSteps = 10, MaxCost = 2m },
            Tools = new AgentToolPolicy
            {
                Allowed = ["search"],
                MaxRisk = "StateChanging",
                HostedTools = ["CodeInterpreter"],
                HttpFetchHosts = ["example.com"],
                McpServers = [new AgentMcpServer("docs", new Uri("https://mcp.example/")) { DefaultRisk = "ReadOnly", AllowedTools = ["read"] }],
            },
            CaptureContent = true,
            Sandbox = new AgentSandboxPolicy { MinimumIsolation = "UserSpaceKernel", MemoryBytes = 1024, NetworkDestinations = ["pypi.org:443"] },
            Retention = new AgentRetention(TimeSpan.FromDays(30), TimeSpan.FromDays(90)),
            Approvals = new AgentApprovalPolicy { Rules = [new AgentApprovalRule("tool:delete") { Assignees = ["group:ops"], RequiredApprovers = 2 }] },
            PrismRag = new AgentPrismRagSettings { Endpoint = new Uri("https://rag.example/"), Workspace = "acme", AllowServiceIdentity = true },
            AllowUriInput = true,
        };

        var merged = InProcessAgentPlane.Merge(settings, current);
        merged.LifecycleDeliveries.Should().Be(current.LifecycleDeliveries);
        merged.Sandbox.Limits!.CpuTime.Should().Be(TimeSpan.FromSeconds(7));
        merged.Sandbox.Limits.MemoryBytes.Should().Be(1024);
        merged.LimitCeiling!.MaxSteps.Should().Be(10);
        merged.LimitCeiling.MaxTokens.Should().Be(RunLimits.Default.MaxTokens);

        var back = InProcessAgentPlane.ToStudio(merged);
        back.Should().BeEquivalentTo(settings, o => o.Excluding(s => s.LimitCeiling).Excluding(s => s.Sandbox));
        back.LimitCeiling!.MaxSteps.Should().Be(10);
        back.LimitCeiling.MaxCost.Should().Be(2m);
        back.Sandbox.MinimumIsolation.Should().Be("UserSpaceKernel");
        back.Sandbox.MemoryBytes.Should().Be(1024);
        back.Sandbox.NetworkDestinations.Should().Equal("pypi.org:443");
    }

    [Fact]
    public void No_sandbox_limit_in_studio_leaves_none_in_the_component()
    {
        var merged = InProcessAgentPlane.Merge(new AgentTenantSettings(), new TenantSettings());
        merged.Sandbox.Limits.Should().BeNull();
        merged.LimitCeiling.Should().BeNull();
    }

    [Fact]
    public void An_unknown_isolation_is_refused_as_invalid() =>
        FluentActions.Invoking(() => InProcessAgentPlane.Merge(new AgentTenantSettings { Sandbox = new AgentSandboxPolicy { MinimumIsolation = "Cardboard" } }, new TenantSettings()))
            .Should().Throw<PlaneException>().Which.Error.Code.Should().Be(PlaneErrors.InvalidRequest);
}

/// <summary>A component's caller carries the groups both ways the components read them.</summary>
public sealed class CallerGroupTests
{
    [Fact]
    public void Groups_are_roles_for_prism_ai_workflow_and_role_claims_for_prism_agents()
    {
        var caller = ComponentCallers.For(new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["ops"] }, ComponentPermissions.Agents);
        caller.IsInRole("ops").Should().BeTrue();
        caller.FindAll("role").Select(c => c.Value).Should().Equal("ops");
    }

    [Fact]
    public void A_principal_that_may_decide_approvals_is_one_of_the_deciders_in_prism_agents_only()
    {
        var decider = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User).WithPermissions(["approvals.decide"]);
        ComponentCallers.For(decider, ComponentPermissions.Agents).IsInRole(ComponentCallers.DecidersGroup).Should().BeTrue();
        ComponentCallers.For(decider, ComponentPermissions.Agents).FindAll("role").Select(c => c.Value).Should().Contain(ComponentCallers.DecidersGroup);
        ComponentCallers.For(decider, ComponentPermissions.Workflow).IsInRole(ComponentCallers.DecidersGroup).Should().BeFalse();
        ComponentCallers.For(new Principal(new WorkspaceId("acme"), "user:vic", PrincipalKind.User), ComponentPermissions.Agents)
            .IsInRole(ComponentCallers.DecidersGroup).Should().BeFalse();
    }
}

/// <summary>A pending request of Prism-Agents, as Studio's pending item.</summary>
public sealed class PendingMappingTests
{
    [Fact]
    public void A_question_of_a_child_run_names_the_child()
    {
        var pending = new Prism.Agents.Hosting.PendingRequest("req-1", Prism.Agents.Hosting.PendingRequestKind.Input)
        {
            Run = new Agents.RunId("child_1"),
            Question = "Which one?",
            ExpiresAt = DateTimeOffset.UnixEpoch.AddDays(1),
        };
        var item = InProcessAgentPlane.ToStudio(pending, new RunId("run_root"), DateTimeOffset.UnixEpoch);
        item.Kind.Should().Be(PendingKind.Question);
        item.Run.Should().Be(new RunId("child_1"));
        item.Request.GetProperty("question").GetString().Should().Be("Which one?");
        item.Request.TryGetProperty("tool", out _).Should().BeFalse();
        item.ExpiresAt.Should().Be(DateTimeOffset.UnixEpoch.AddDays(1));
        item.Component.Should().Be(ComponentPermissions.Agents);
        item.Request.ValueKind.Should().Be(JsonValueKind.Object);
    }
}

/// <summary>The component versions this build was tested against are embedded at build time, and a version of the same major, not older, is
/// supported (L06, section 8).</summary>
public sealed class PlaneVersionTests
{
    [Theory]
    [InlineData("prism-gateway")]
    [InlineData("prism-agents")]
    [InlineData("prism-workflow")]
    public void Each_component_has_its_tested_version_and_the_loaded_one_is_supported(string component)
    {
        PlaneVersions.Tested(component).Should().NotBeNullOrEmpty();
        var type = component switch
        {
            "prism-gateway" => typeof(Prism.Gateway.IModelGateway),
            "prism-agents" => typeof(Prism.Agents.IAgentRunner),
            _ => typeof(Prism.Workflows.Api.IInstanceLauncher),
        };
        PlaneVersions.SupportsComponent(component, PlaneVersions.Of(type)).Should().BeTrue();
    }

    [Theory]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.1", true)]
    [InlineData("1.0.0-alpha.1", "1.2.3", true)]
    [InlineData("1.2.0", "1.1.9", false)]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("1.0.0", null, false)]
    [InlineData(null, "1.0.0", false)]
    [InlineData("1.0.0", "unknown", false)]
    public void A_version_is_within_when_it_has_the_tested_major_and_is_not_older(string? tested, string? version, bool within) =>
        PlaneVersions.IsWithin(tested, version).Should().Be(within);

    [Fact]
    public void A_component_without_a_tested_version_is_not_supported() =>
        PlaneVersions.SupportsComponent("prism-nothing", "1.0.0").Should().BeFalse();
}

/// <summary>A component's health is its own checks, run by name (L06, section 8).</summary>
public sealed class ComponentHealthTests
{
    private static ComponentHealth Health(params (string Name, HealthStatus Status)[] checks)
    {
        var services = new ServiceCollection();
        var builder = services.AddHealthChecks();
        foreach (var (name, status) in checks)
        {
            builder.AddCheck(name, () => new HealthCheckResult(status));
        }

        services.AddLogging();
        return new ComponentHealth(services.BuildServiceProvider().GetRequiredService<HealthCheckService>());
    }

    [Fact]
    public void Checks_are_the_gateways_by_name_and_studios_own_are_nobodys()
    {
        ComponentHealth.OwnedByGateway("prism-gateway-store").Should().BeTrue();
        ComponentHealth.OwnedByAgents("prism-gateway-store").Should().BeFalse();
        ComponentHealth.OwnedByAgents("run-host").Should().BeTrue();
        ComponentHealth.OwnedByAgents("prism-studio-plane-agent").Should().BeFalse();
    }

    [Fact]
    public async Task A_failing_check_of_a_component_makes_it_unreachable_and_another_components_does_not()
    {
        var health = Health(("prism-gateway-store", HealthStatus.Unhealthy), ("run-host", HealthStatus.Healthy), ("optional", HealthStatus.Degraded));
        var (Reachable, Detail) = await health.RunAsync(ComponentHealth.OwnedByGateway, TestContext.Current.CancellationToken);
        Reachable.Should().BeFalse();
        Detail.Should().Contain("prism-gateway-store");
        (await health.RunAsync(ComponentHealth.OwnedByAgents, TestContext.Current.CancellationToken)).Should().Be((true, (string?)null));
    }

    [Fact]
    public async Task A_planes_health_carries_the_components_reachability()
    {
        var health = Health(("prism-gateway-store", HealthStatus.Unhealthy));
        var plane = new InProcessModelPlane(Substitute.For<IGatewayAdministration>(), Substitute.For<IModelCatalogue>(),
            Substitute.For<Prism.Gateway.Management.IUsageReader>(), Substitute.For<IModelGateway>(), health);
        var answer = await plane.CheckAsync(TestContext.Current.CancellationToken);
        answer.Reachable.Should().BeFalse();
        answer.Supported.Should().BeTrue();
        answer.Detail.Should().Contain("prism-gateway-store");
    }
}
