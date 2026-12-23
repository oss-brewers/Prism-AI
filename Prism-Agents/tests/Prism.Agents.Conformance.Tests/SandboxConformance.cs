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
