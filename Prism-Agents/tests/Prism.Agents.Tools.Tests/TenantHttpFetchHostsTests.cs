using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using static Prism.Agents.Tools.Tests.ToolCalls;

namespace Prism.Agents.Tools.Tests;

/// <summary>A tenant's list of the hosts <c>http_fetch</c> may reach (<c>TenantSettings.Tools.HttpFetchHosts</c>; design 09, section 2): an
/// allow-list of outbound hosts is the intersection of the deployment's, here the hosts the tool was added with, and the tenant's. A tenant
/// without a list has the tool's; one with a list narrows it, for the first request and for the host a redirect ended at, and the refusal is
/// audited with the reason that it was the tenant's.</summary>
[Trait("Category", "Component")]
public sealed class TenantHttpFetchHostsTests
{
    private static BuiltInToolProvider Fetch() => BuiltInTools.Create(t => t.AddHttpFetch(o => o.AllowedHosts.Add("*.example.com")));

    private static async Task WithHostsAsync(IServiceProvider services, IReadOnlyList<string>? hosts)
    {
        var tenants = services.GetRequiredService<ITenantStore>();
        await tenants.CreateAsync(Acme, new NewTenant { CreatedAt = DateTimeOffset.UtcNow }, Ct);
        await tenants.WriteSettingsAsync(Acme, new TenantSettings { Tools = new ToolPolicy { HttpFetchHosts = hosts } }, 0, "operator", Ct);
    }

    [Fact]
    public async Task A_host_the_tool_allows_and_the_tenant_lists_is_fetched()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/guide", "<p>Hello</p>");
        await using var services = Services(web);
        await WithHostsAsync(services, ["docs.example.com"]);

        var result = (JsonElement)(await CallAsync(Fetch(), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/guide")))!;

        result.GetProperty("content").GetString().Should().Be("<p>Hello</p>");
    }

    [Fact]
    public async Task A_host_the_tool_allows_and_the_tenant_does_not_list_is_refused_without_a_request_and_audited()
    {
        var web = new ScriptedWeb().Page("https://api.example.com/keys", "secret");
        var audit = Substitute.For<IAuditWriter>();
        await using var services = Services(web, audit);
        await WithHostsAsync(services, ["docs.example.com"]);

        var call = () => CallAsync(Fetch(), BuiltInTools.HttpFetch, Context(services), ("url", "https://api.example.com/keys"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.host_not_allowed");
        web.Requests.Should().BeEmpty();
        await audit.Received(1).WriteAsync(Acme, Arg.Is<AuditRecordDraft>(d => d.Action == AuditActions.OutboundBlocked && d.Details["reason"] == "not_allowed_by_tenant"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_tenant_cannot_widen_the_tools_hosts()
    {
        var web = new ScriptedWeb().Page("https://evil.example.net/", "x");
        await using var services = Services(web);
        await WithHostsAsync(services, ["evil.example.net", "*"]);

        var call = () => CallAsync(Fetch(), BuiltInTools.HttpFetch, Context(services), ("url", "https://evil.example.net/"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.host_not_allowed", "the tool's own hosts bound the tenant's");
        web.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_redirect_to_a_host_the_tenant_does_not_list_returns_nothing()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/moved", "moved", redirectedTo: "https://cdn.example.com/page");
        await using var services = Services(web);
        await WithHostsAsync(services, ["docs.example.com"]);

        var call = () => CallAsync(Fetch(), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/moved"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.host_not_allowed");
    }

    [Fact]
    public async Task A_tenant_without_a_list_has_the_tools_hosts()
    {
        var web = new ScriptedWeb().Page("https://api.example.com/status", "ok");
        await using var services = Services(web);
        await WithHostsAsync(services, null);

        var result = (JsonElement)(await CallAsync(Fetch(), BuiltInTools.HttpFetch, Context(services), ("url", "https://api.example.com/status")))!;

        result.GetProperty("content").GetString().Should().Be("ok");
    }
}
