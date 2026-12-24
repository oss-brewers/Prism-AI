using System.Reflection;
using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Conformance.Tests;

// WP-6.1: TCK-SANDBOX's contract cases on the fake provider of the testing package, with sessions and without, as a provider's test project
// derives the suite (design 03, section 6; design 10, section 16). The container and remote providers derive it in WP-6.2 and WP-6.5.

/// <summary>The fake provider, with sessions, and the suite's programs in its script.</summary>
public class FakeSandboxFixture : ISandboxFixture
{
    /// <summary>The suite's programs in the fake's script.</summary>
    public static SandboxPrograms FakePrograms { get; } = new()
    {
        Language = FakeSandboxProvider.Language,
        PrintHello = "print hello",
        ExitThree = "error failed\nexit 3",
        RunForever = "sleep",
        ReturnInput = "return-input value",
        WriteFile = "write out.txt done",
        ReadFile = "read in.txt",
        Flood = "flood 5000",
        PrintUser = "whoami",
        PrintEnvironment = "env",
        ConnectOut = "connect",
        ForkMany = "fork 200",
        FillDisk = "fill 67108864",
        BurnProcessor = "burn",
        ExhaustMemory = "alloc 1073741824",
    };

    public SandboxPrograms Programs => FakePrograms;

    public virtual ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) => ValueTask.FromResult<ISandboxProvider>(new FakeSandboxProvider());
}

/// <summary>The fake provider with no sessions: each acquisition is a new sandbox.</summary>
public sealed class StatelessFakeSandboxFixture : FakeSandboxFixture
{
    public override ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) =>
        ValueTask.FromResult<ISandboxProvider>(new FakeSandboxProvider(capabilities: SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput));
}

[Trait("Category", "Conformance")]
public sealed class FakeSandboxConformance(FakeSandboxFixture fixture) : SandboxProviderConformanceTests<FakeSandboxFixture>(fixture), IClassFixture<FakeSandboxFixture>;

[Trait("Category", "Conformance")]
public sealed class StatelessFakeSandboxConformance(StatelessFakeSandboxFixture fixture)
    : SandboxProviderConformanceTests<StatelessFakeSandboxFixture>(fixture), IClassFixture<StatelessFakeSandboxFixture>;

/// <summary>WP-6.1: TCK-SANDBOX fails against providers broken on purpose (design 03, section 6, "self-tested"): one that gives one tenant's
/// session sandbox to another tenant, one that ignores the minimum, and one whose probe reports a level its sandboxes do not have.</summary>
[Trait("Category", "Conformance")]
public sealed class SandboxKitSelfTests
{
    [Fact]
    public async Task The_suite_catches_a_provider_that_gives_a_sandbox_to_another_tenant()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new TenantBlind(p))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.A_sessions_sandbox_is_kept_and_given_to_no_other_session_or_tenant));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_ignores_the_minimum()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new MinimumBlind(p))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.A_sandbox_below_the_minimum_is_refused));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_whose_probe_reports_its_configuration()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new ProbeLiar(p))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.A_sandbox_reports_the_level_the_probe_found));
    }

    // WP-6.9: the cases it adds catch the weak providers the plan names (ConformanceKitSelfTests, WP-1.3's idea).
    [Fact]
    public async Task The_suite_catches_a_provider_with_a_network()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new Rewriting(p, "connect", e => e with { StandardOutput = "connected\n" }))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.The_network_is_closed_by_default));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_runs_code_as_root()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new Rewriting(p, "whoami", e => e with { StandardOutput = "0\n" }))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.Code_does_not_run_as_root));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_ignores_the_time_limit()
    {
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new Rewriting(p, "sleep", e => e with { TimedOut = false, ExitCode = 0, LimitsReached = [] }))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.The_time_limit_stops_a_program_and_is_reported));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_ignores_the_process_disk_and_processor_limits()
    {
        var failing = await FailingCasesAsync(new Suite(new BrokenFixture(p => new Rewriting(p, null, e => e with { ExitCode = 0, LimitsReached = [] }))));
        failing.Should().Contain([nameof(SandboxProviderConformanceTests<>.The_process_limit_holds_and_names_itself),
            nameof(SandboxProviderConformanceTests<>.The_disk_limit_holds_and_names_itself), nameof(SandboxProviderConformanceTests<>.The_processor_time_limit_holds_and_names_itself)]);
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_shows_the_hosts_environment()
    {
        // The host's variables at the moment of the execution, the one the case sets among them.
        (await FailingCasesAsync(new Suite(new BrokenFixture(p => new Rewriting(p, "env", e => e with { StandardOutput = string.Join('\n', Environment.GetEnvironmentVariables().Keys.Cast<string>()) }))))).Should()
            .Contain(nameof(SandboxProviderConformanceTests<>.No_variable_of_the_host_is_visible));
    }

    [Fact]
    public async Task The_suite_catches_a_provider_that_keeps_a_sandbox_past_its_idle_limit_or_its_session()
    {
        var failing = await FailingCasesAsync(new Suite(new BrokenFixture(p => new Immortal(p))));
        failing.Should().Contain([nameof(SandboxProviderConformanceTests<>.A_sessions_sandbox_is_destroyed_with_its_files_at_its_idle_limit),
            nameof(SandboxProviderConformanceTests<>.An_ended_sessions_sandbox_is_never_handed_out_again)]);
    }

    [Fact]
    public async Task Every_case_passes_or_is_skipped_on_the_fake_when_run_the_same_way()
    {
        (await FailingCasesAsync(new FakeSandboxConformance(new FakeSandboxFixture()))).Should().BeEmpty();
        (await FailingCasesAsync(new StatelessFakeSandboxConformance(new StatelessFakeSandboxFixture()))).Should().BeEmpty();
    }

    // Runs every case and returns the names of those that failed; a case skipped for a capability is not a failure.
    private static async Task<List<string>> FailingCasesAsync(object suite)
    {
        var failed = new List<string>();
        foreach (var method in suite.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.GetCustomAttribute<FactAttribute>() is not null))
        {
            try
            {
                await (Task)method.Invoke(suite, null)!;
            }
            catch (Exception e)
            {
                if (!e.Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal))
                {
                    failed.Add(method.Name);
                }
            }
        }

        return failed;
    }

    private sealed class Suite(BrokenFixture fixture) : SandboxProviderConformanceTests<BrokenFixture>(fixture);

    private sealed class BrokenFixture(Func<FakeSandboxProvider, ISandboxProvider> breaks) : ISandboxFixture
    {
        public SandboxPrograms Programs => FakeSandboxFixture.FakePrograms;

        public ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) => ValueTask.FromResult(breaks(new FakeSandboxProvider()));
    }

    private abstract class Wrapper(ISandboxProvider inner) : ISandboxProvider
    {
        public virtual SandboxProviderDescriptor Descriptor => inner.Descriptor;

        public virtual ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => inner.ProbeIsolationAsync(ct);

        public virtual ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => inner.AcquireAsync(spec, ct);

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);

        public virtual ValueTask<bool> EndSessionAsync(Tenancy.TenantId tenant, SessionId session, CancellationToken ct) => inner.EndSessionAsync(tenant, session, ct);
    }

    // A provider whose sandboxes report what a weak runtime would: the execution of a program that has the directive (any program when null)
    // is changed as given.
    private sealed class Rewriting(ISandboxProvider inner, string? directive, Func<SandboxExecution, SandboxExecution> change) : Wrapper(inner)
    {
        public override async ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => new RewritingSandbox(await base.AcquireAsync(spec, ct), directive, change);
    }

    private sealed class RewritingSandbox(ISandbox inner, string? directive, Func<SandboxExecution, SandboxExecution> change) : ISandbox
    {
        public string Id => inner.Id;

        public SandboxIsolation Isolation => inner.Isolation;

        public string ImageDigest => inner.ImageDigest;

        public bool IsNew => inner.IsNew;

        public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
        {
            var applies = directive is null || request.Code.StartsWith(directive, StringComparison.Ordinal);
            if (applies && directive == "sleep")
            {
                // A runtime that ignores the limit: the program "ends" by itself.
                return change(new SandboxExecution(0, string.Empty, string.Empty, null, TimeSpan.Zero, false, false));
            }

            var execution = await inner.ExecuteAsync(request, ct);
            return applies ? change(execution) : execution;
        }

        public ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct) => inner.CopyInAsync(name, content, length, ct);

        public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct) => inner.ListOutputAsync(ct);

        public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct) => inner.CopyOutAsync(name, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // A provider that never destroys a session's sandbox: neither at its idle limit nor when the session ends.
    private sealed class Immortal(ISandboxProvider inner) : Wrapper(inner)
    {
        public override ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => base.AcquireAsync(spec with { IdleLimit = TimeSpan.FromDays(1) }, ct);

        public override ValueTask<bool> EndSessionAsync(Tenancy.TenantId tenant, SessionId session, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private sealed class TenantBlind(ISandboxProvider inner) : Wrapper(inner)
    {
        public override ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => base.AcquireAsync(spec with { Tenant = new("shared") }, ct);
    }

    private sealed class MinimumBlind(ISandboxProvider inner) : Wrapper(inner)
    {
        public override ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => base.AcquireAsync(spec with { MinimumIsolation = SandboxIsolation.SharedKernel }, ct);
    }

    private sealed class ProbeLiar(ISandboxProvider inner) : Wrapper(inner)
    {
        public override ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => ValueTask.FromResult(SandboxIsolation.VirtualMachine);
    }
}
