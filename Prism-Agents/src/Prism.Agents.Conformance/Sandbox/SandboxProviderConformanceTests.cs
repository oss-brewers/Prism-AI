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
/// capability is skipped, with the reason, for a provider that does not declare it. WP-6.9 adds the cases design 10, section 16 lists beyond
/// Prism-RAG's kit: code does not run as root, no variable of the host is visible, the network is closed by default, the process, disk and
/// processor-time limits hold and name themselves, a session's sandbox is destroyed with its files at its idle limit, and an ended session's
/// sandbox is never handed out again; a case whose program the fixture does not give is skipped, with the reason. The escape set is
/// <see cref="SandboxEscapeTests{TFixture}"/>.</summary>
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
        await acquire.Should().ThrowAsync<PermanentPortException>("a language the provider does not run is refused for good, which no retry changes (WP-9.5, G-5)");
    }

    /// <summary>Cancelling an execution stops the program within <see cref="CancellationBound"/>, before its wall clock (WP-9.5, G-5).</summary>
    [Fact]
    public async Task Cancellation_stops_a_program()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        // The default wall clock (60 seconds) is above the bound, so that only the cancellation can end the program within it.
        var spec = Spec(Tenants.First);
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
            var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.RunForever), cancel.Token);
            await run.Should().ThrowAsync<OperationCanceledException>();
            System.Diagnostics.Stopwatch.GetElapsedTime(started).Should().BeLessThan(CancellationBound, "a cancelled program is stopped, not left to its wall clock");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    /// <summary>The memory limit stops a program that takes more, before its wall clock, and the result names it (SBX-6; WP-9.5, G-6).</summary>
    [Fact]
    public async Task The_memory_limit_holds_and_names_itself()
    {
        var execution = await RunAsync(Need(Programs.ExhaustMemory, nameof(SandboxPrograms.ExhaustMemory)), r => r with { TimeLimit = TimeSpan.FromSeconds(45) },
            SandboxLimits.Default with { MemoryBytes = 128L * 1024 * 1024, WallClock = TimeSpan.FromSeconds(45) });
        execution.TimedOut.Should().BeFalse("the memory limit stops it first");
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.MemoryBytes));
    }

    /// <summary>Code runs as an unprivileged user, never as root (SBX-8).</summary>
    [Fact]
    public async Task Code_does_not_run_as_root()
    {
        var execution = await RunAsync(Need(Programs.PrintUser, nameof(SandboxPrograms.PrintUser)));
        execution.ExitCode.Should().Be(0, execution.StandardError);
        long.TryParse(execution.StandardOutput.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var user)
            .Should().BeTrue($"the program writes its user's id, not '{execution.StandardOutput.Trim()}'");
        user.Should().NotBe(0, "code never runs as root");
    }

    /// <summary>No variable of the host's environment is visible to code (SBX-7; design 10, section 6): a variable set in the host's process
    /// before the sandbox is made is not among those a program sees.</summary>
    [Fact]
    public async Task No_variable_of_the_host_is_visible()
    {
        var program = Need(Programs.PrintEnvironment, nameof(SandboxPrograms.PrintEnvironment));
        var name = $"PRISM_AGENTS_TCK_HOST_{Guid.NewGuid():N}".ToUpperInvariant();
        Environment.SetEnvironmentVariable(name, "host-only");
        try
        {
            var execution = await RunAsync(program);
            execution.ExitCode.Should().Be(0, execution.StandardError);
            var seen = execution.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            seen.Should().NotBeEmpty("a program sees at least the sandbox's own path");
            seen.Should().NotContain(name).And.NotContain(v => v.Contains("host-only", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    /// <summary>With no network list, code reaches neither an address nor a name (SBX-5).</summary>
    [Fact]
    public async Task The_network_is_closed_by_default()
    {
        var execution = await RunAsync(Need(Programs.ConnectOut, nameof(SandboxPrograms.ConnectOut)), r => r with { TimeLimit = TimeSpan.FromSeconds(30) });
        execution.StandardOutput.Should().Contain("refused").And.NotContain("connected");
    }

    /// <summary>The process limit stops a program that starts too many, and the result names it (SBX-6).</summary>
    [Fact]
    public async Task The_process_limit_holds_and_names_itself()
    {
        var execution = await RunAsync(Need(Programs.ForkMany, nameof(SandboxPrograms.ForkMany)), r => r with { TimeLimit = TimeSpan.FromSeconds(30) },
            SandboxLimits.Default with { Processes = 16 });
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.Processes));
    }

    /// <summary>The disk limit of the work folder stops a program that fills it, and the result names it (SBX-6).</summary>
    [Fact]
    public async Task The_disk_limit_holds_and_names_itself()
    {
        var execution = await RunAsync(Need(Programs.FillDisk, nameof(SandboxPrograms.FillDisk)), r => r with { TimeLimit = TimeSpan.FromSeconds(30) },
            SandboxLimits.Default with { WorkDiskBytes = 4 * 1024 * 1024 });
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.WorkDiskBytes));
    }

    /// <summary>The processor-time limit stops a program before its wall clock does, and the result names it (SBX-6).</summary>
    [Fact]
    public async Task The_processor_time_limit_holds_and_names_itself()
    {
        var execution = await RunAsync(Need(Programs.BurnProcessor, nameof(SandboxPrograms.BurnProcessor)), r => r with { TimeLimit = TimeSpan.FromSeconds(45) },
            SandboxLimits.Default with { CpuTime = TimeSpan.FromSeconds(2), WallClock = TimeSpan.FromSeconds(45) });
        execution.TimedOut.Should().BeFalse("the processor-time limit stops it first");
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.CpuTime));
    }

    /// <summary>A session's sandbox that is idle past its limit is destroyed with its files: the next acquisition is a new sandbox (SBX-4).</summary>
    [Fact]
    public async Task A_sessions_sandbox_is_destroyed_with_its_files_at_its_idle_limit()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.Sessions | SandboxCapabilities.FileOutput);
        var spec = Spec(Tenants.First) with { IdleLimit = TimeSpan.FromSeconds(1) };
        try
        {
            await using (var first = await provider.AcquireAsync(spec, Ct))
            {
                await first.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.WriteFile), Ct);
            }

            await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
            await using var later = await provider.AcquireAsync(spec, Ct);
            later.IsNew.Should().BeTrue("the idle sandbox was destroyed");
            (await later.ListOutputAsync(Ct)).Should().BeEmpty("its files went with it");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    /// <summary>A session that was ended is never handed out again: its sandbox and files are gone (SBX-4).</summary>
    [Fact]
    public async Task An_ended_sessions_sandbox_is_never_handed_out_again()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.Sessions | SandboxCapabilities.FileOutput);
        var spec = Spec(Tenants.First);
        try
        {
            await using (var first = await provider.AcquireAsync(spec, Ct))
            {
                await first.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.WriteFile), Ct);
            }

            await provider.EndSessionAsync(spec.Tenant, spec.Session, Ct);
            await using var again = await provider.AcquireAsync(spec, Ct);
            again.IsNew.Should().BeTrue("an ended session's sandbox is not kept");
            (await again.ListOutputAsync(Ct)).Should().BeEmpty();
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    /// <summary>How long a cancelled execution may take to end: Prism-RAG's bound of 45 seconds (WP-9.5, G-5).</summary>
    protected static TimeSpan CancellationBound { get; } = TimeSpan.FromSeconds(45);

    /// <summary>Skips a case, with the reason.</summary>
    /// <param name="reason">Why.</param>
    protected static void Skip(string reason) => throw new InvalidOperationException(DynamicSkip + reason);

    // xUnit v3 reports a test whose exception message starts with this token as skipped, with the rest as the reason; Assert.Skip throws
    // the same, from a package the conformance suites do not reference.
    private const string DynamicSkip = "$XunitDynamicSkip$";

    private static string Need(string? program, string name) => program ?? throw new InvalidOperationException(DynamicSkip + $"the fixture gives no {name} program");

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
        var spec = Spec(Tenants.First, limits);
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var request = new SandboxRequest(Programs.Language, code);
            return await sandbox.ExecuteAsync(change is null ? request : change(request), Ct);
        }
        finally
        {
            // A session's sandbox is kept by a provider with sessions: each case ends its own, so that nothing is left behind.
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }
}
