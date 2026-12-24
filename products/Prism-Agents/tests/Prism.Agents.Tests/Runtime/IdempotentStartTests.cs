using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.6: a retried start never creates a second run (design 04, section 4; AGT-14).</summary>
[Trait("Category", "Component")]
public sealed class IdempotentStartTests
{
    [Fact]
    public async Task The_same_key_and_request_return_the_same_run()
    {
        await using var host = await MultiTenantAsync();
        var first = await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "order-1042" }, Ct);
        var again = await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "order-1042" }, Ct);
        (again.Id, again.Session, again.Tenant).Should().Be((first.Id, first.Session, first.Tenant));
        (await RunsAsync(host, "acme")).Should().ContainSingle();
    }

    [Fact]
    public async Task The_same_key_with_another_request_is_a_conflict()
    {
        await using var host = await MultiTenantAsync();
        await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "order-1042" }, Ct);
        foreach (var other in new[] { Request("acme", "Cancel my order.") with { IdempotencyKey = "order-1042" },
            Request("acme", agent: "reader") with { IdempotencyKey = "order-1042" }, Request("acme") with { IdempotencyKey = "order-1042", DryRun = true } })
        {
            var start = () => host.Runner.StartAsync(other, Ct).AsTask();
            var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
            (error.Code, error.Kind).Should().Be((AgentErrorCodes.RunIdempotencyConflict, ErrorKind.Conflict));
        }

        (await RunsAsync(host, "acme")).Should().ContainSingle();
    }

    [Fact]
    public async Task A_retry_with_a_fresh_token_or_other_metadata_is_the_same_request()
    {
        await using var host = await MultiTenantAsync();
        var first = await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "k", UserTokens = new Dictionary<string, string> { ["prism-rag"] = "t1" } }, Ct);
        var retry = await host.Runner.StartAsync(Request("acme") with
        {
            IdempotencyKey = "k",
            UserTokens = new Dictionary<string, string> { ["prism-rag"] = "t2" },
            Metadata = new Dictionary<string, string> { ["attempt"] = "2" }
        }, Ct);
        retry.Id.Should().Be(first.Id);
    }

    [Fact]
    public async Task Two_concurrent_starts_with_one_key_create_one_run()
    {
        await using var host = await MultiTenantAsync();
        var handles = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "same" }, Ct), Ct)));
        handles.Select(h => h.Id).Distinct().Should().ContainSingle();
        (await RunsAsync(host, "acme")).Should().ContainSingle();
    }

    [Fact]
    public async Task A_key_is_scoped_to_its_tenant()
    {
        await using var host = await MultiTenantAsync();
        var acme = await host.Runner.StartAsync(Request("acme") with { IdempotencyKey = "same" }, Ct);
        var globex = await host.Runner.StartAsync(Request("globex") with { IdempotencyKey = "same" }, Ct);
        globex.Id.Should().NotBe(acme.Id);
        (globex.Tenant.Value, acme.Tenant.Value).Should().Be(("globex", "acme"));
        (await RunsAsync(host, "acme")).Should().ContainSingle();
        (await RunsAsync(host, "globex")).Should().ContainSingle();
    }

    [Fact]
    public async Task The_same_run_identifier_is_the_same_run()
    {
        await using var host = await MultiTenantAsync();
        var run = new RunId("host-supplied-1");
        var first = await host.Runner.StartAsync(Request("acme") with { Run = run }, Ct);
        var again = await host.Runner.StartAsync(Request("acme") with { Run = run }, Ct);
        (first.Id, again.Id).Should().Be((run, run));
        var other = () => host.Runner.StartAsync(Request("acme", "Something else.") with { Run = run }, Ct).AsTask();
        (await other.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunIdempotencyConflict);
    }
}
