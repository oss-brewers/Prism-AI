using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Net;
using Prism.Agents.Sandbox;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tests.Orchestration;
using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.SecurityReview;

/// <summary>WP-9.4: the cases of the fail-closed inventory (<c>products/Prism-Agents/docs/security/fail-closed-inventory.md</c>) that the earlier work
/// packages had not written: a tenant resolver that throws and one that never answers; a tenant store that throws something other than a
/// time-out; the outbound guard's resolver that throws and one that never answers; an isolation probe that never answers; and the store of
/// the concurrent-run counter that cannot be written. Each refuses what it guards, and none lets it happen (design 09, section 10; SEC-9).</summary>
[Trait("Category", "Security")]
public sealed class FailClosedReviewTests
{
    [Fact]
    public async Task A_tenant_resolver_that_throws_refuses_the_start_and_creates_nothing()
    {
        var resolver = Substitute.For<ITenantResolver>();
        resolver.ResolveAsync(default!, default).ReturnsForAnyArgs<ValueTask<TenantId?>>(_ => throw new InvalidOperationException("the identity provider broke"));
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(resolver)));

        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();

        await start.Should().ThrowAsync<Exception>();
        (await RunsAsync(host, "acme")).Should().BeEmpty("a run never comes into being without its tenant");
    }

    [Fact]
    public async Task A_tenant_resolver_that_never_answers_starts_nothing_and_the_caller_is_released_by_its_own_time_limit()
    {
        var never = new TaskCompletionSource<TenantId?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = Substitute.For<ITenantResolver>();
        resolver.ResolveAsync(default!, default).ReturnsForAnyArgs(c => new ValueTask<TenantId?>(never.Task.WaitAsync(c.ArgAt<CancellationToken>(1))));
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(resolver)));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(200));

        var start = () => host.Runner.StartAsync(Request("acme"), limit.Token).AsTask();

        await start.Should().ThrowAsync<OperationCanceledException>();
        (await RunsAsync(host, "acme")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_tenant_store_that_throws_refuses_the_run_and_says_a_retry_can_succeed()
    {
        var failing = Substitute.For<ITenantStore>();
        failing.GetAsync(default, default).ReturnsForAnyArgs<ValueTask<TenantRecord?>>(_ => throw new InvalidOperationException("the connection was reset"));
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(failing)));

        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();

        var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
        (error.Code, error.Retryable).Should().Be((AgentErrorCodes.TenantUnavailable, true));
    }

    [Fact]
    public async Task An_outbound_name_that_cannot_be_resolved_is_refused_and_nothing_is_sent()
    {
        var guard = new OutboundGuard(new OutboundHttpOptions(), (_, _) => throw new SocketException((int)SocketError.HostNotFound));
        using var handler = guard.CreateHandler();
        using var client = new HttpMessageInvoker(new OutboundRequestHandler(guard) { InnerHandler = handler });

        var calling = () => client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://unresolvable.example.test/"), Ct);

        await calling.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task An_outbound_resolution_that_does_not_answer_is_cut_by_the_connection_time_limit()
    {
        var guard = new OutboundGuard(new OutboundHttpOptions { ConnectTimeout = TimeSpan.FromMilliseconds(200) },
            async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return [IPAddress.Parse("93.184.216.34")]; });
        using var handler = guard.CreateHandler();
        using var client = new HttpMessageInvoker(new OutboundRequestHandler(guard) { InnerHandler = handler });

        var calling = () => client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://slow-resolver.example.test/"), Ct);

        (await calling.Should().ThrowAsync<Exception>()).Which.Should().Match<Exception>(e => e is HttpRequestException || e is OperationCanceledException,
            "the connection is given up, not made");
    }

    [Fact]
    public async Task An_isolation_probe_that_never_answers_runs_no_code()
    {
        var provider = new HangingProbe(new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel));
        var (services, policy) = Sandboxes.Sandboxes.Create(null, null, provider);
        await using var _ = services;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(200));

        var plan = () => policy.Sandbox.PlanAsync(Sandboxes.Sandboxes.Request(), limit.Token).AsTask();

        await plan.Should().ThrowAsync<Exception>();
        provider.Inner.Acquired.Should().BeEmpty("no sandbox is acquired while its level is unknown");
    }

    [Fact]
    public async Task A_concurrent_run_counter_that_cannot_be_written_refuses_the_run()
    {
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.Decorate<IRunStore>((inner, _) => new UncountableRunStore(inner))));

        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();

        await start.Should().ThrowAsync<Exception>();
        (await RunsAsync(host, "acme")).Should().BeEmpty("the admission and its counter are one write; when it fails no run exists");
    }

    // A provider whose probe never answers until it is cancelled.
    private sealed class HangingProbe(FakeSandboxProvider inner) : ISandboxProvider
    {
        public FakeSandboxProvider Inner => inner;

        public SandboxProviderDescriptor Descriptor => inner.Descriptor;

        public async ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return SandboxIsolation.UserSpaceKernel;
        }

        public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => inner.AcquireAsync(spec, ct);

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);
    }

    // A run store whose admission, which counts the tenant's concurrent runs in the same write, cannot be written.
    private sealed class UncountableRunStore(IRunStore inner) : IRunStore
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct) =>
            ValueTask.FromException<RunAdmission>(new TimeoutException("the quota counter's row could not be locked in time"));

        public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.GetAsync(tenant, run, ct);

        public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(tenant, idempotencyKey, ct);

        public ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct) => inner.ListAsync(tenant, query, ct);

        public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct) => inner.SetHostReferenceAsync(tenant, run, hostReference, ct);

        public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) => inner.ProjectAsync(tenant, run, projection, ct);

        public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.DeleteAsync(tenant, run, ct);
    }
}
