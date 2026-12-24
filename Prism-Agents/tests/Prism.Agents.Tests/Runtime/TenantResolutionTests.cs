using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.6: a run cannot come into being without a tenant (design 09, section 1; TEN-2).</summary>
[Trait("Category", "Component")]
public sealed class TenantResolutionTests
{
    [Fact]
    public async Task The_single_tenant_resolver_answers_its_tenant_for_every_call()
    {
        var resolver = TenantResolvers.SingleTenant();
        (await resolver.ResolveAsync(new TenantResolutionContext(null, new ServiceCollection().BuildServiceProvider()), Ct)).Should().Be(TenantId.Default);
        await using var host = await AgentTestHost.Create().WithTenant("solo").WithModel("helper")
            .WithAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper")).Idle().BuildAsync(Ct);
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Hi")] }, Ct);
        handle.Tenant.Value.Should().Be("solo");
        (await host.Services.GetRequiredService<ITenantStore>().GetAsync(handle.Tenant, Ct)).Should().NotBeNull("a single-tenant host creates its tenant");
    }

    [Fact]
    public async Task A_resolver_that_returns_nothing_refuses_the_start_and_creates_nothing()
    {
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(TenantResolvers.From(_ => null))));
        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();
        var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
        (error.Code, error.Retryable).Should().Be((AgentErrorCodes.TenantUnresolved, false));
        (await RunsAsync(host, "acme")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_multi_tenant_host_without_a_resolver_refuses_every_start()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Tenancy.Mode = TenancyMode.Resolver).AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper"));
        await using var provider = services.BuildServiceProvider();
        var start = () => provider.GetRequiredService<IAgentRunner>().StartAsync(Request("acme"), Ct).AsTask();
        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantUnresolved);
        provider.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Tenancy.Mode.Should().Be(TenancyMode.Resolver);
    }

    [Fact]
    public async Task The_claim_resolver_reads_the_callers_claim_and_refuses_one_that_is_not_a_tenant()
    {
        var resolver = TenantResolvers.FromClaim("tenant");
        var services = new ServiceCollection().BuildServiceProvider();
        (await resolver.ResolveAsync(new TenantResolutionContext(Caller("acme"), services), Ct)).Should().Be(new TenantId("acme"));
        (await resolver.ResolveAsync(new TenantResolutionContext(Caller("not a tenant!"), services), Ct)).Should().BeNull();
        (await resolver.ResolveAsync(new TenantResolutionContext(new ClaimsPrincipal(), services), Ct)).Should().BeNull();
        (await resolver.ResolveAsync(new TenantResolutionContext(null, services), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task The_tenant_of_a_session_is_the_tenant_of_the_request()
    {
        await using var host = await MultiTenantAsync();
        var session = new SessionId("shared-session");
        var acme = await host.Runner.StartAsync(Request("acme", "Acme's secret.") with { Session = session }, Ct);
        var globex = await host.Runner.StartAsync(Request("globex", "Globex's question.") with { Session = session }, Ct);
        (acme.Session, globex.Session).Should().Be((session, session));
        var sessions = host.Services.GetRequiredService<ISessionStore>();
        var acmeMessages = await sessions.ReadMessagesAsync(acme.Tenant, session, MessageRange.All, Ct).ToListAsync(Ct);
        var globexMessages = await sessions.ReadMessagesAsync(globex.Tenant, session, MessageRange.All, Ct).ToListAsync(Ct);
        acmeMessages.Should().ContainSingle().Which.ToChatMessage().Text.Should().Be("Acme's secret.");
        globexMessages.Should().ContainSingle().Which.ToChatMessage().Text.Should().Be("Globex's question.", "the same identifier in another tenant is another session");
    }

    [Fact]
    public async Task The_host_can_replace_the_resolver_on_the_builder()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().UseTenantResolver(TenantResolvers.SingleTenant(new TenantId("mine")))
            .AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper"));
        await using var provider = services.BuildServiceProvider();
        var handle = await provider.GetRequiredService<IAgentRunner>().StartAsync(new RunRequest { Agent = "support", Input = [] }, Ct);
        handle.Tenant.Value.Should().Be("mine");
    }

    // WP-3.3: the header resolver, the audit of an unresolved call, and a tenant fixed for the run.

    [Fact]
    public async Task The_header_resolver_reads_the_requests_header_and_refuses_one_that_is_not_a_tenant()
    {
        var resolver = TenantResolvers.FromHeader("X-Tenant-Id");
        var services = new ServiceCollection().BuildServiceProvider();
        (await resolver.ResolveAsync(new TenantResolutionContext(null, services) { Headers = new Dictionary<string, string> { ["x-tenant-id"] = "acme" } }, Ct))
            .Should().Be(new TenantId("acme"), "a header name is compared without regard to case");
        (await resolver.ResolveAsync(new TenantResolutionContext(null, services) { Headers = new Dictionary<string, string> { ["X-Tenant-Id"] = "not a tenant" } }, Ct)).Should().BeNull();
        (await resolver.ResolveAsync(new TenantResolutionContext(null, services), Ct)).Should().BeNull();
        var collection = new ServiceCollection();
        collection.AddPrismAgents().UseTenantResolver(resolver).AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper"));
        await using var provider = collection.BuildServiceProvider();
        var handle = await provider.GetRequiredService<IAgentRunner>().StartAsync(
            new RunRequest { Agent = "support", Input = [], Headers = new Dictionary<string, string> { ["X-Tenant-Id"] = "globex" } }, Ct);
        handle.Tenant.Value.Should().Be("globex");
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    public async Task A_host_with_the_header_resolver_starts_only_in_the_development_environment(string environment, bool refused)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new Microsoft.Extensions.Hosting.HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = environment });
        builder.Services.AddPrismAgents(o => o.Stores.InMemory.AllowInProduction = true).UseTenantResolver(TenantResolvers.FromHeader("X-Tenant-Id"));
        using var host = builder.Build();
        var start = () => host.StartAsync(Ct);
        if (refused)
        {
            (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Tenancy");
        }
        else
        {
            await start.Should().NotThrowAsync();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task An_unresolved_call_is_audited_as_tenant_unresolved_in_the_system_chain()
    {
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(TenantResolvers.From(_ => null))));
        var start = () => host.Runner.StartAsync(Request("acme") with { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u-17")], "test")) }, Ct).AsTask();
        await start.Should().ThrowAsync<RunRefusedException>();
        var audit = host.Services.GetRequiredService<IAuditStore>();
        var record = (await audit.ReadAsync(TenantId.System, AuditRange.All, Ct).ToListAsync(Ct)).Should().ContainSingle().Which;
        (record.Action, record.ActorId, record.TargetId, record.Outcome).Should().Be(("tenant.unresolved", "u-17", "support", "denied"));
        (await audit.VerifyAsync(TenantId.System, AuditRange.All, Ct)).Intact.Should().BeTrue();
    }

    [Fact]
    public async Task The_unresolved_refusal_stands_when_its_audit_record_cannot_be_written()
    {
        var audit = Substitute.For<IAuditStore>();
        audit.AppendAsync(default, default!, default).ReturnsForAnyArgs<ValueTask<AuditRecord>>(_ => throw new TimeoutException("no database"));
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(TenantResolvers.From(_ => null)).AddSingleton(audit)));
        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();
        var refusal = (await start.Should().ThrowAsync<RunRefusedException>()).Which;
        refusal.Error.Code.Should().Be(AgentErrorCodes.TenantUnresolved);
        refusal.InnerException.Should().BeOfType<TimeoutException>();
    }

    [Fact]
    public async Task A_tenant_cannot_be_changed_within_a_run()
    {
        await using var host = await MultiTenantAsync();
        var run = RunId.New(host.Time);
        var acme = await host.Runner.StartAsync(Request("acme", "Acme's question.") with { Run = run }, Ct);
        var globex = await host.Runner.StartAsync(Request("globex", "Globex's question.") with { Run = run }, Ct);
        (acme.Tenant.Value, globex.Tenant.Value).Should().Be(("acme", "globex"), "the same run id under another caller is another tenant's run");
        var runs = host.Services.GetRequiredService<IRunStore>();
        (await runs.GetAsync(acme.Tenant, run, Ct))!.Tenant.Should().Be(acme.Tenant, "the run keeps the tenant it was admitted under");
        (await RunsAsync(host, "acme")).Should().ContainSingle();
        (await RunsAsync(host, "globex")).Should().ContainSingle();
        TenantId.TryParse("$system", out _).Should().BeFalse("no resolver can answer the reserved tenant");
        System.Text.Json.JsonSerializer.Deserialize<TenantId>("\"$system\"").Should().Be(TenantId.System);
    }

    // WP-4.14 (design 08, section 7): the host's own code that knows the tenant, such as an agent node of a business workflow, names it.
    [Fact]
    public async Task A_request_that_names_its_tenant_is_admitted_in_it_without_asking_the_resolver()
    {
        var asked = 0;
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(TenantResolvers.From(_ =>
        {
            Interlocked.Increment(ref asked);
            return null;
        }))));

        var handle = await host.Runner.StartAsync(Request("ignored", "From the workflow.") with { Tenant = new TenantId("acme") }, Ct);

        handle.Tenant.Value.Should().Be("acme");
        asked.Should().Be(0, "the resolver is not asked for a tenant the host's code names");
        (await RunsAsync(host, "acme")).Should().ContainSingle();
    }
}
