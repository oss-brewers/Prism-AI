using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing;
using Xunit;

namespace Prism.Agents.Conformance.Sandbox;

/// <summary><c>TCK-SANDBOX</c>, the contract of the port (design 10, sections 1 to 4 and 16; SBX-1 to SBX-4): the descriptor and health; the
/// level a sandbox reports is the level probed, and a sandbox below the minimum is refused; a program's output, its exit code as a result, its
/// result from its inputs, the time and output limits; files in and out; a session's sandbox is kept and given to no other session or tenant,
/// and nothing is left where no session is declared; an unknown language is refused; cancellation stops a program. A case that needs a
/// capability is skipped, with the reason, for a provider that does not declare it. The escape set and the limits that need a real runtime
/// (memory, processes, disk, the network list) join with the container provider (WP-6.2, WP-6.3, WP-6.9).</summary>
/// <typeparam name="TFixture">The provider's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class SandboxProviderConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ISandboxFixture
{
    /// <summary>The provider's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    /// <summary>Two tenants of this case, apart from every other case's.</summary>
    protected TwoTenantFixture Tenants { get; } = new("tck-sbx");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SandboxPrograms Programs => Fixture.Programs;

    /// <summary>The provider describes itself and reports its health.</summary>
    [Fact]
    public async Task The_descriptor_names_the_provider_and_its_languages_and_health_is_reported()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        provider.Descriptor.Id.Should().NotBeNullOrWhiteSpace();
        provider.Descriptor.Runs(Programs.Language).Should().BeTrue("the fixture's programs are in a language the provider declares");
        provider.Descriptor.Capabilities.HasFlag(SandboxCapabilities.HostToolCalls).Should().BeFalse("host tool calls are not in version 1.0");
        (await provider.CheckHealthAsync(Ct)).Healthy.Should().BeTrue();
    }

    /// <summary>The level a sandbox reports is the level the probe found, which is a level of the port (SBX-3).</summary>
    [Fact]
    public async Task A_sandbox_reports_the_level_the_probe_found()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        var probed = await provider.ProbeIsolationAsync(Ct);
        Enum.IsDefined(probed).Should().BeTrue();
        await using var sandbox = await provider.AcquireAsync(Spec(Tenants.First), Ct);
        sandbox.Isolation.Should().Be(probed, "the level reported is the level of the runtime in use");
        sandbox.ImageDigest.Should().StartWith("sha256:", "an image is pinned by digest");
    }

    /// <summary>A sandbox is refused when the minimum asked for is above what the provider gives (SBX-2).</summary>
    [Fact]
    public async Task A_sandbox_below_the_minimum_is_refused()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        var probed = await provider.ProbeIsolationAsync(Ct);
        if (probed == SandboxIsolation.VirtualMachine)
        {
            Skip("the provider gives the highest level, so no minimum is above it");
        }

        var acquire = async () => await provider.AcquireAsync(Spec(Tenants.First) with { MinimumIsolation = probed + 1 }, Ct);
        await acquire.Should().ThrowAsync<Exception>("no fallback to a weaker level");
    }

    /// <summary>A program's output is returned, with its exit code.</summary>
    [Fact]
    public async Task A_programs_output_is_returned()
    {
        var execution = await RunAsync(Programs.PrintHello);
        (execution.ExitCode, execution.StandardOutput.Trim(), execution.TimedOut, execution.OutputTruncated).Should().Be((0, "hello", false, false));
    }

    /// <summary>A program that fails is a result, with its exit code and its error stream, not an exception.</summary>
    [Fact]
    public async Task A_failing_program_is_a_result_not_an_exception()
    {
        var execution = await RunAsync(Programs.ExitThree);
        execution.ExitCode.Should().Be(3);
        execution.StandardError.Should().NotBeEmpty();
    }

    /// <summary>What a program returns is the result, from its inputs.</summary>
    [Fact]
    public async Task A_result_is_returned_from_the_inputs()
    {
        var execution = await RunAsync(Programs.ReturnInput, r => r with { Inputs = new Dictionary<string, JsonElement> { ["value"] = JsonElement.Parse("""{"n":42}""") } });
        execution.Result.Should().NotBeNull();
        JsonElement.DeepEquals(execution.Result!.Value, JsonElement.Parse("""{"n":42}""")).Should().BeTrue();
    }

    /// <summary>A program that runs past the time limit is stopped, and the result says so.</summary>
    [Fact]
    public async Task The_time_limit_stops_a_program_and_is_reported()
    {
        var execution = await RunAsync(Programs.RunForever, r => r with { TimeLimit = TimeSpan.FromMilliseconds(300) });
        execution.TimedOut.Should().BeTrue();
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.WallClock));
    }

    /// <summary>Output past the limit is cut, and the result says so.</summary>
    [Fact]
    public async Task The_output_limit_cuts_the_output_and_is_reported()
    {
        var execution = await RunAsync(Programs.Flood, limits: SandboxLimits.Default with { OutputBytes = 1024 });
        execution.OutputTruncated.Should().BeTrue();
        Encoding.UTF8.GetByteCount(execution.StandardOutput).Should().BeLessThanOrEqualTo(1024);
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.OutputBytes));
    }

    /// <summary>A file copied in is read by a program, and a file a program wrote is listed and copied out.</summary>
    [Fact]
    public async Task Files_go_in_and_out()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput);
        await using var sandbox = await provider.AcquireAsync(Spec(Tenants.First), Ct);
        var content = Encoding.UTF8.GetBytes("from the host");
        await sandbox.CopyInAsync("in.txt", new MemoryStream(content), content.Length, Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.ReadFile), Ct)).StandardOutput.Should().Contain("from the host");
        (await sandbox.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.WriteFile), Ct)).ExitCode.Should().Be(0);
        (await sandbox.ListOutputAsync(Ct)).Should().Contain(f => f.Name == "out.txt");
        await using var output = await sandbox.CopyOutAsync("out.txt", Ct);
        (await new StreamReader(output).ReadToEndAsync(Ct)).Trim().Should().Be("done");
    }

    /// <summary>A file above the file limit is refused at copy (design 10, section 4).</summary>
    [Fact]
    public async Task A_file_above_the_limit_is_refused_at_copy()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.FileInput);
        await using var sandbox = await provider.AcquireAsync(Spec(Tenants.First, SandboxLimits.Default with { FileBytes = 16 }), Ct);
        var content = new byte[64];
        var copy = async () => await sandbox.CopyInAsync("big.bin", new MemoryStream(content), content.Length, Ct);
        await copy.Should().ThrowAsync<Exception>();
    }

    /// <summary>A session's sandbox is kept with its files, and given to no other session and no other tenant (SBX-4).</summary>
    [Fact]
    public async Task A_sessions_sandbox_is_kept_and_given_to_no_other_session_or_tenant()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.Sessions | SandboxCapabilities.FileOutput);
        var session = SessionId.New(TimeProvider.System);
        await using (var first = await provider.AcquireAsync(Spec(Tenants.First, session: session), Ct))
        {
            first.IsNew.Should().BeTrue();
            await first.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.WriteFile), Ct);
        }

        await using (var again = await provider.AcquireAsync(Spec(Tenants.First, session: session), Ct))
        {
            again.IsNew.Should().BeFalse("the session's sandbox is kept");
            (await again.ListOutputAsync(Ct)).Should().Contain(f => f.Name == "out.txt");
        }

        await using var otherSession = await provider.AcquireAsync(Spec(Tenants.First), Ct);
        otherSession.IsNew.Should().BeTrue();
        (await otherSession.ListOutputAsync(Ct)).Should().BeEmpty("another session's sandbox is never this one");
        await using var otherTenant = await provider.AcquireAsync(Spec(Tenants.Second, session: session), Ct);
        otherTenant.IsNew.Should().BeTrue();
        (await otherTenant.ListOutputAsync(Ct)).Should().BeEmpty("the same session id in another tenant is another session");
    }

    /// <summary>A provider that declares no sessions leaves nothing from one acquisition to the next.</summary>
    [Fact]
    public async Task Nothing_is_left_from_one_sandbox_to_the_next_where_no_session_is_declared()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        if (provider.Descriptor.Capabilities.HasFlag(SandboxCapabilities.Sessions))
        {
            Skip("the provider declares Sessions");
        }

        var session = SessionId.New(TimeProvider.System);
        await using (var first = await provider.AcquireAsync(Spec(Tenants.First, session: session), Ct))
        {
            await first.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.WriteFile), Ct);
        }

        await using var second = await provider.AcquireAsync(Spec(Tenants.First, session: session), Ct);
        second.IsNew.Should().BeTrue();
        if (provider.Descriptor.Capabilities.HasFlag(SandboxCapabilities.FileOutput))
        {
            (await second.ListOutputAsync(Ct)).Should().BeEmpty();
        }
    }

    /// <summary>A language the provider does not run is refused, not run as another.</summary>
    [Fact]
    public async Task An_unknown_language_is_refused()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        var acquire = async () => await provider.AcquireAsync(Spec(Tenants.First) with { Language = "no-such-language" }, Ct);
        await acquire.Should().ThrowAsync<Exception>();
    }

    /// <summary>Cancelling an execution stops the program.</summary>
    [Fact]
    public async Task Cancellation_stops_a_program()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        await using var sandbox = await provider.AcquireAsync(Spec(Tenants.First), Ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.RunForever), cancel.Token);
        await run.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>Skips a case, with the reason.</summary>
    /// <param name="reason">Why.</param>
    protected static void Skip(string reason) => throw new InvalidOperationException(DynamicSkip + reason);

    // xUnit v3 reports a test whose exception message starts with this token as skipped, with the rest as the reason; Assert.Skip throws
    // the same, from a package the conformance suites do not reference.
    private const string DynamicSkip = "$XunitDynamicSkip$";

    private static void Require(ISandboxProvider provider, SandboxCapabilities needed)
    {
        var missing = needed & ~provider.Descriptor.Capabilities;
        if (missing != SandboxCapabilities.None)
        {
            Skip($"the provider does not declare {missing}");
        }
    }

    private SandboxSpec Spec(Tenancy.TenantId tenant, SandboxLimits? limits = null, SessionId? session = null) =>
        new(tenant, session ?? SessionId.New(TimeProvider.System), Programs.Language, SandboxIsolation.SharedKernel, limits ?? SandboxLimits.Default, SandboxNetwork.None, TimeSpan.FromMinutes(1));

    private async Task<SandboxExecution> RunAsync(string code, Func<SandboxRequest, SandboxRequest>? change = null, SandboxLimits? limits = null)
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        await using var sandbox = await provider.AcquireAsync(Spec(Tenants.First, limits), Ct);
        var request = new SandboxRequest(Programs.Language, code);
        return await sandbox.ExecuteAsync(change is null ? request : change(request), Ct);
    }
}
