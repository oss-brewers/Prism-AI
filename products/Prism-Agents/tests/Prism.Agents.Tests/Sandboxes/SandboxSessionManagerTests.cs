using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Tests.Sandboxes.Sandboxes;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.3: the sandbox of a session across tool calls (design 10, section 3; SBX-4): kept by the provider for the tenant and the session,
/// given to no other session or tenant, ended with the session on every provider; when a session that had state gets a new sandbox, because
/// the run resumed in another process or the sandbox was removed, the acquisition says that the state was lost, with the notice for the model.</summary>
[Trait("Category", "Component")]
public sealed class SandboxSessionManagerTests
{
    [Fact]
    public async Task A_sessions_sandbox_is_kept_between_acquisitions_with_its_files_and_no_notice()
    {
        var provider = new FakeSandboxProvider();
        var (services, policy) = Create(o => o.Tenancy.SingleTenant(), null, provider);
        await using var _ = services;
        var request = Request();
        await using (var first = (await policy.SandboxSessions.AcquireAsync(request, Ct)).Sandbox)
        {
            first.IsNew.Should().BeTrue();
            await first.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write state.txt kept"), Ct);
        }

        var again = await policy.SandboxSessions.AcquireAsync(request with { HadExecutions = true }, Ct);
        await using (again.Sandbox)
        {
            (again.Sandbox.IsNew, again.StateLost, again.Notice).Should().Be((false, false, null));
            (await again.Sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "read state.txt"), Ct)).StandardOutput.Should().Contain("kept");
        }
    }

    [Fact]
    public async Task After_a_resume_in_another_process_the_sandbox_is_new_and_the_model_is_told_that_state_was_lost()
    {
        var request = Request();
        var (first, firstPolicy) = Create(o => o.Tenancy.SingleTenant(), null, new FakeSandboxProvider());
        await using (first)
        {
            await using var sandbox = (await firstPolicy.SandboxSessions.AcquireAsync(request, Ct)).Sandbox;
            await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write state.txt kept"), Ct);
        }

        // Another process: its provider keeps nothing of the first's, and the session's history says that code ran.
        var (second, secondPolicy) = Create(o => o.Tenancy.SingleTenant(), null, new FakeSandboxProvider());
        await using var _ = second;
        var resumed = await secondPolicy.SandboxSessions.AcquireAsync(request with { HadExecutions = true }, Ct);
        await using (resumed.Sandbox)
        {
            (resumed.Sandbox.IsNew, resumed.StateLost).Should().Be((true, true));
            resumed.Notice.Should().Be(SandboxSessionManager.ResetNotice).And.Contain("reset");
            (await resumed.Sandbox.ListOutputAsync(Ct)).Should().BeEmpty("a sandbox lives on the host that made it");
        }

        var fresh = await secondPolicy.SandboxSessions.AcquireAsync(Request(), Ct);
        await using (fresh.Sandbox)
        {
            (fresh.StateLost, fresh.Notice).Should().Be((false, null), "a session in which no code ran has no state to lose");
        }
    }

    [Fact]
    public async Task A_session_whose_sandbox_was_removed_in_this_process_is_told_so_without_the_caller_saying_it()
    {
        var provider = new FakeSandboxProvider();
        var (services, policy) = Create(o => o.Tenancy.SingleTenant(), null, provider);
        await using var _ = services;
        var request = Request();
        await (await policy.SandboxSessions.AcquireAsync(request, Ct)).Sandbox.DisposeAsync();
        (await provider.EndSessionAsync(request.Tenant, request.Session, Ct)).Should().BeTrue("the provider removed it, as at its idle limit");
        var after = await policy.SandboxSessions.AcquireAsync(request, Ct);
        await using (after.Sandbox)
        {
            (after.Sandbox.IsNew, after.StateLost).Should().Be((true, true));
        }
    }

    [Fact]
    public async Task Ending_a_session_destroys_its_sandbox_on_every_provider_and_no_other_sessions()
    {
        var first = new FakeSandboxProvider(id: "first");
        var second = new FakeSandboxProvider(id: "second");
        var (services, policy) = Create(o => o.Tenancy.SingleTenant(), null, first, second);
        await using var _ = services;
        var ending = Request();
        var other = Request();
        await (await policy.SandboxSessions.AcquireAsync(ending, Ct)).Sandbox.DisposeAsync();
        await (await policy.SandboxSessions.AcquireAsync(other, Ct)).Sandbox.DisposeAsync();
        policy.SandboxSessions.Count.Should().Be(2);
        (await policy.SandboxSessions.EndSessionAsync(ending.Tenant, ending.Session, Ct)).Should().BeTrue();
        (await policy.SandboxSessions.EndSessionAsync(ending.Tenant, ending.Session, Ct)).Should().BeFalse("nothing is kept for it any more");
        policy.SandboxSessions.Count.Should().Be(1);
        var after = await policy.SandboxSessions.AcquireAsync(ending, Ct);
        await using (after.Sandbox)
        {
            after.Sandbox.IsNew.Should().BeTrue();
            after.StateLost.Should().BeFalse("a session that was ended starts again with nothing to lose");
        }

        var kept = await policy.SandboxSessions.AcquireAsync(other, Ct);
        await using (kept.Sandbox)
        {
            kept.Sandbox.IsNew.Should().BeFalse("another session is untouched");
        }
    }

    [Fact]
    public async Task The_same_session_id_in_another_tenant_is_another_sandbox()
    {
        var provider = new FakeSandboxProvider();
        var (services, policy) = Create(null, null, provider);
        await using var _ = services;
        var acme = Request();
        var globex = acme with { Tenant = new TenantId("globex") };
        await using (var first = (await policy.SandboxSessions.AcquireAsync(acme, Ct)).Sandbox)
        {
            await first.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write secret.txt acme"), Ct);
        }

        var other = await policy.SandboxSessions.AcquireAsync(globex, Ct);
        await using (other.Sandbox)
        {
            (other.Sandbox.IsNew, other.StateLost).Should().Be((true, false));
            (await other.Sandbox.ListOutputAsync(Ct)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_provider_that_keeps_nothing_has_no_session_to_end()
    {
        ISandboxProvider plain = new KeepsNothing();
        (await plain.EndSessionAsync(Acme, SessionId.New(TimeProvider.System), Ct)).Should().BeFalse();
    }

    private sealed class KeepsNothing : ISandboxProvider
    {
        public SandboxProviderDescriptor Descriptor { get; } = new() { Id = "plain" };

        public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => ValueTask.FromResult(SandboxIsolation.SharedKernel);

        public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(SandboxHealth.Ok);
    }
}
