using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.5: whose identity retrieval runs under (design 07, section 6.3; CTX-5). The user's token is sent; with none, retrieval is refused,
/// unless the run has no user and both the tenant and the definition allow the service identity; one user's token is never used for another's
/// run; and a token is held in memory only.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagIdentityTests
{
    [Fact]
    public async Task The_users_token_from_the_request_is_sent_and_the_users_permissions_apply()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => o with { Datasets = ["contracts"] })), Connected(), ScriptedSteps.Answer("Three years."));

        var run = await host.RunAsync(AsAnn("contract term", token: "user-token-bob"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.RequestsTo("POST /api/v1/retrieval").Single().Authorization.Should().Be("Bearer user-token-bob");
        var audit = (await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, AuditRange.All, Ct).ToListAsync(Ct)).Single(r => r.Action == Audit.AuditActions.KnowledgeRetrieve);
        audit.Details["identity"].Should().Be("user");
    }

    [Fact]
    public async Task A_resumed_run_with_no_token_in_memory_asks_the_hosts_token_provider_for_its_user()
    {
        var fake = FakePrismRag.Standard();
        var tokens = new RagTokens();
        tokens.ByUser["ann"] = "user-token-ann";
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), new RigOptions(Tokens: tokens), ScriptedSteps.Answer("30 days."));

        await host.RunAsync(AsAnn("refunds", token: null), Ct);

        tokens.Asked.Should().ContainSingle().Which.Should().Be((host.Tenant, "ann", PrismRagConnection.Audience));
        fake.RequestsTo("POST /api/v1/retrieval").Single().Authorization.Should().Be("Bearer user-token-ann");
    }

    [Fact]
    public async Task A_run_of_a_user_with_no_token_is_refused_and_never_falls_back_to_the_tenants_key()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { AllowServiceIdentity = true })), Connected(allowServiceIdentity: true),
            ScriptedSteps.Answer("never"));

        var run = await host.RunAsync(AsAnn("refunds", token: null), Ct);

        (run.Status, run.EndReason).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable));
        run.Result.Error!.Message.Should().Contain("never falls back to the tenant's key");
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task The_service_identity_is_used_only_where_the_tenant_and_the_definition_both_allow_it(bool tenantAllows, bool agentAllows, bool used)
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { AllowServiceIdentity = agentAllows })),
            Connected(allowServiceIdentity: tenantAllows), ScriptedSteps.Answer("30 days."));

        var run = await host.RunAsync(Anonymous("refunds"), Ct);

        if (used)
        {
            run.Status.Should().Be(RunStatus.Completed);
            fake.RequestsTo("POST /api/v1/retrieval").Single().Authorization.Should().Be("Bearer tenant-key-acme");
        }
        else
        {
            (run.Status, run.EndReason).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable));
            fake.Requests.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task One_users_token_is_never_used_for_another_users_run()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => o with { Datasets = ["contracts"] })), Connected(),
            ScriptedSteps.Answer("One."), ScriptedSteps.Answer("Two."), ScriptedSteps.Answer("Three."));

        await host.RunAsync(AsAnn("contract term"), Ct);
        await host.RunAsync(AsAnn("contract term", token: "user-token-bob") with { User = new RunPrincipal(new UserId("bob")) }, Ct);
        var third = await host.RunAsync(AsAnn("contract term", token: null) with { User = new RunPrincipal(new UserId("cid")) }, Ct);

        fake.RequestsTo("POST /api/v1/retrieval").Select(r => r.Authorization).Should().Equal("Bearer user-token-ann", "Bearer user-token-bob");
        third.Status.Should().Be(RunStatus.Failed, "the third user has no token of their own, and nobody else's is used");
    }

    [Fact]
    public async Task A_token_is_in_no_journal_event_or_store()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("30 days [1]."));

        var run = await host.RunAsync(AsAnn("refunds", token: "user-token-ann"), Ct);

        var items = await host.Services.GetRequiredService<IContextItemStore>().ReadAsync(host.Tenant, run.Result.Run, Ct);
        items.Select(i => i.Content.GetRawText() + i.Sources?.GetRawText()).Should().NotContain(t => t.Contains("user-token-ann", StringComparison.Ordinal));
        run.Events.Select(e => System.Text.Json.JsonSerializer.Serialize(e, e.GetType())).Should().NotContain(t => t.Contains("user-token-ann", StringComparison.Ordinal));
        var audit = await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, AuditRange.All, Ct).ToListAsync(Ct);
        audit.SelectMany(r => r.Details.Values).Should().NotContain(v => v.Contains("user-token-ann", StringComparison.Ordinal));
        host.Services.GetRequiredService<Security.IRunTokens>().Find(host.Tenant, run.Result.Run, PrismRagConnection.Audience).Should().BeNull("the token is dropped when the run ends");
    }
}
