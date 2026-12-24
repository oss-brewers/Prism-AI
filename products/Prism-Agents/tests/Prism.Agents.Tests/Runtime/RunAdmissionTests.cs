using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.6: admission's checks, in order, each refusal with its code, and a refused start leaves no run (design 04, section 4).</summary>
[Trait("Category", "Component")]
public sealed class RunAdmissionTests
{
    [Fact]
    public async Task Each_refusal_comes_in_order_with_its_code_and_leaves_no_run()
    {
        await using var host = await MultiTenantAsync();
        var tenants = host.Services.GetRequiredService<ITenantStore>();
        var acme = new TenantId("acme");
        await tenants.CreateAsync(acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await tenants.SetStatusAsync(acme, TenantStatus.Suspended, Ct);
        await tenants.WriteSettingsAsync(acme, new TenantSettings { Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging } }, 0, "operator", Ct);
        await tenants.WriteQuotaAsync(acme, new QuotaLimit(Prism.Agents.Storage.QuotaKind.ConcurrentRuns, 0), Ct);

        // Every condition fails; each step fixes the first, and the next refusal is the next check's.
        var request = Request("acme") with { Caller = null, Agent = "nobody", Limits = RunLimits.Default with { MaxSteps = 500 } };
        await RefusedAsync(request, AgentErrorCodes.TenantUnresolved, ErrorKind.Forbidden);
        request = request with { Caller = Caller("acme") };
        await RefusedAsync(request, AgentErrorCodes.TenantSuspended, ErrorKind.Forbidden);
        await tenants.SetStatusAsync(acme, TenantStatus.Active, Ct);
        await RefusedAsync(request, AgentErrorCodes.AgentUnknown, ErrorKind.NotFound);
        request = request with { Agent = "support", AgentVersion = "9" };
        (await RefusedAsync(request, AgentErrorCodes.AgentUnknown, ErrorKind.NotFound)).Message.Should().Contain("version '9'");
        request = request with { AgentVersion = "1" };
        (await RefusedAsync(request, AgentErrorCodes.PolicyNotPermitted, ErrorKind.PolicyDenied)).Message.Should().Contain("refund_order");
        await tenants.WriteSettingsAsync(acme, new TenantSettings(), 1, "operator", Ct);
        (await RefusedAsync(request, AgentErrorCodes.LimitsAboveCeiling, ErrorKind.Validation)).Message.Should().Contain("MaxSteps");
        request = request with { Limits = RunLimits.Default with { MaxSteps = 0 } };
        await RefusedAsync(request, AgentErrorCodes.LimitsInvalid, ErrorKind.Validation);
        request = request with { Limits = RunLimits.Default with { MaxSteps = 30 } };
        var quota = await RefusedAsync(request, AgentErrorCodes.QuotaExceeded, ErrorKind.LimitExceeded);
        (quota.Retryable, quota.RetryAfter, quota.Metadata!["quota"], quota.Metadata["limit"]).Should().Be((true, TimeSpan.Zero, "concurrent_runs", 0L));

        (await RunsAsync(host, "acme")).Should().BeEmpty("a refused start creates nothing");
        (await host.Services.GetRequiredService<ISessionStore>().ListAsync(acme, new SessionQuery(), Ct)).Items.Should().BeEmpty();
        await tenants.WriteQuotaAsync(acme, new QuotaLimit(Prism.Agents.Storage.QuotaKind.ConcurrentRuns, 1), Ct);
        var admitted = await host.Runner.StartAsync(request, Ct);
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(acme, admitted.Id, Ct);
        (run!.Status, run.AgentVersion, run.SettingsVersion, run.Limits.MaxSteps).Should().Be((RunStatus.Pending, "1", 2, 30));
        await RefusedAsync(request with { IdempotencyKey = "another" }, AgentErrorCodes.QuotaExceeded, ErrorKind.LimitExceeded);

        async Task<AgentError> RefusedAsync(RunRequest refused, string code, ErrorKind kind)
        {
            var start = () => host.Runner.StartAsync(refused, Ct).AsTask();
            var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
            (error.Code, error.Kind).Should().Be((code, kind));
            AgentErrorCatalogue.TryGet(error.Code, out _).Should().BeTrue();
            return error;
        }
    }

    [Fact]
    public async Task An_image_for_a_model_that_does_not_accept_images_is_refused_before_the_run_exists()
    {
        await using var host = await MultiTenantAsync();
        var image = new ChatMessage(ChatRole.User, [new TextContent("What is on this label?"), new DataContent(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png")]);
        var start = () => host.Runner.StartAsync(Request("acme", agent: "reader") with { Input = [image] }, Ct).AsTask();
        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ModelCapabilityMissing);
        await host.Runner.StartAsync(Request("acme") with { Input = [image] }, Ct);
        (await RunsAsync(host, "acme")).Should().ContainSingle().Which.AgentName.Should().Be("support");
    }

    [Fact]
    public async Task The_limits_are_the_agents_narrowed_to_the_tenants_ceiling_unless_the_request_sets_its_own()
    {
        await using var host = await MultiTenantAsync();
        var tenants = host.Services.GetRequiredService<ITenantStore>();
        var acme = new TenantId("acme");
        await tenants.CreateAsync(acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await tenants.WriteSettingsAsync(acme, new TenantSettings { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxSteps = 10 } }, 0, "operator", Ct);
        var runs = host.Services.GetRequiredService<IRunStore>();
        var narrowed = await runs.GetAsync(acme, (await host.Runner.StartAsync(Request("acme"), Ct)).Id, Ct);
        narrowed!.Limits.MaxSteps.Should().Be(10, "the agent's 25 steps are narrowed to the tenant's ceiling");
        var asked = await runs.GetAsync(acme, (await host.Runner.StartAsync(Request("acme") with { Limits = RunLimits.Default with { MaxSteps = 8 } }, Ct)).Id, Ct);
        asked!.Limits.MaxSteps.Should().Be(8);
        var above = () => host.Runner.StartAsync(Request("acme") with { Limits = RunLimits.Default with { MaxSteps = 11 } }, Ct).AsTask();
        (await above.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.LimitsAboveCeiling);
    }

    [Fact]
    public async Task A_request_without_an_agent_is_an_argument_error()
    {
        await using var host = await MultiTenantAsync();
        var start = () => host.Runner.StartAsync(Request("acme") with { Agent = " " }, Ct).AsTask();
        await start.Should().ThrowAsync<ArgumentException>();
    }
}
