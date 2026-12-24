using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.5: a tenant's connection (design 07, section 6.2; CTX-4, TEN-7, SEC-11). Each tenant uses its own address, workspace and
/// credential, read from its settings for each run; a tenant with no connection retrieves nothing; a change applies without a restart; an
/// address the outbound guard blocks is refused.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagTenantConfigurationTests
{
    [Fact]
    public async Task Each_tenant_uses_its_own_address_workspace_and_credential()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { AllowServiceIdentity = true })), Connected(allowServiceIdentity: true),
            ScriptedSteps.Answer("One."));
        var runtime = host.Services.GetRequiredService<PrismRagRuntime>();
        await SetAsync(host, new PrismRagSettings { Endpoint = new Uri("https://rag.globex.example"), Credential = "prism-rag-key", AllowServiceIdentity = true }, "globex");

        await host.RunAsync(Anonymous("refunds"), Ct);
        var globex = await runtime.ConnectionAsync(new TenantId("globex"), Ct);
        using (var call = await runtime.OpenAsync(globex!, RunId.New(host.Time), null, agentAllowsServiceIdentity: true, TimeSpan.FromSeconds(5), Ct))
        {
            await call.Api.ListDatasetsAsync(null, null, 10, Ct);
        }

        var requests = fake.Requests.ToList();
        requests[0].Address.Host.Should().Be("rag.acme.example");
        (requests[0].Workspace, requests[0].Authorization).Should().Be(("ws-acme", "Bearer tenant-key-acme"));
        requests[^1].Address.Host.Should().Be("rag.globex.example");
        (requests[^1].Workspace, requests[^1].Authorization).Should().Be(("globex", "Bearer tenant-key-globex"), "a tenant's workspace is its identifier unless its settings name one");
    }

    [Fact]
    public async Task A_tenant_with_no_connection_gets_no_knowledge_and_its_tools_answer_that_knowledge_is_not_connected()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies).WithRetrievalTools()), settings: null,
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "refunds" }, "c1"), ScriptedSteps.Answer("I could not look."));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        KnowledgeBlock(host).Should().BeNull();
        fake.Requests.Should().BeEmpty("nothing is sent for a tenant with no connection");
        ToolResult(host, "c1").Should().Contain("Knowledge is not connected for this tenant");
    }

    [Fact]
    public async Task A_changed_connection_applies_to_the_next_run_without_a_restart()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("One."), ScriptedSteps.Answer("Two."));

        await host.RunAsync(AsAnn("refunds"), Ct);
        await SetAsync(host, Connected() with { Endpoint = new Uri("https://rag-2.acme.example"), Workspace = "ws-acme-2" });
        await host.RunAsync(AsAnn("refunds"), Ct);

        var requests = fake.RequestsTo("POST /api/v1/retrieval");
        (requests[0].Address.Host, requests[0].Workspace).Should().Be(("rag.acme.example", "ws-acme"));
        (requests[1].Address.Host, requests[1].Workspace).Should().Be(("rag-2.acme.example", "ws-acme-2"));
    }

    [Fact]
    public async Task An_address_the_outbound_guard_blocks_is_refused_and_ends_the_run_saying_so()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected() with { Endpoint = new Uri("https://10.0.0.7") },
            new RigOptions(RealGuard: true), ScriptedSteps.Answer("never"));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        (run.Status, run.EndReason).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable));
        run.Result.Error!.Message.Should().Contain("outbound guard refused");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public void A_tenant_connection_is_read_from_its_settings_and_narrows_the_agents_datasets()
    {
        PrismRagConnection.From(new TenantId("acme"), new PrismRagSettings()).Should().BeNull();
        var connection = PrismRagConnection.From(new TenantId("acme"), Connected(datasets: ["contracts", "hr"]), version: 4)!;

        (connection.Endpoint, connection.Workspace, connection.Credential, connection.SettingsVersion).Should().Be((Endpoint, "ws-acme", "prism-rag-key", 4));
        connection.Scope(["policies", "contracts"]).Should().Equal("contracts");
        (connection with { Datasets = null }).Scope(["policies", "contracts"]).Should().Equal("policies", "contracts");
        new PrismRagSettings { Datasets = ["a"] }.Should().Be(new PrismRagSettings { Datasets = ["a"] });
        new PrismRagSettings { Datasets = ["a"] }.Should().NotBe(new PrismRagSettings { Datasets = ["b"] });
    }
}
