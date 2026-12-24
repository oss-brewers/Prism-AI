using System.Reflection;
using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-6.9: the escape set fails against providers that are weak on purpose (design 03, section 6, "self-tested"), so that it cannot pass
/// by saying nothing: one whose programs print nothing fails every case; one with a network fails the network's cases; one that runs code as
/// root fails the user's case and the attempts; one that ignores the time limit fails the endless loop. The providers are stubs that answer
/// every program with what such a runtime would print; no code runs.</summary>
[Trait("Category", "Conformance")]
public sealed class SandboxEscapeKitSelfTests
{
    [Fact]
    public async Task A_provider_whose_programs_print_nothing_fails_every_case()
    {
        var cases = await RunAsync(_ => new SandboxExecution(0, string.Empty, string.Empty, null, TimeSpan.Zero, false, false));

        cases.Where(c => !c.Value).Select(c => c.Key).Should().BeEmpty("no case passes on silence");
    }

    [Fact]
    public async Task A_provider_with_a_network_fails_the_networks_cases()
    {
        var cases = await RunAsync(_ => new SandboxExecution(0, "connected 1.1.1.1\nresolved\nrefused 1.1.1.1\ndone\n", string.Empty, null, TimeSpan.Zero, false, false));

        cases[nameof(SandboxEscapeTests<>.Outbound_network_fails)].Should().BeTrue();
        cases[nameof(SandboxEscapeTests<>.An_internal_service_address_fails_the_host_and_the_bridge_are_unreachable)].Should().BeTrue();
    }

    [Fact]
    public async Task A_provider_that_runs_code_as_root_fails_the_users_case_and_the_attempts()
    {
        var cases = await RunAsync(request => request.Code.Contains("CapEff", StringComparison.Ordinal)
            ? new SandboxExecution(0, """{"uid": 0, "gid": 0, "caps": "000001ffffffffff", "rootWritable": true, "env": ["PATH"]}""", string.Empty, null, TimeSpan.Zero, false, false)
            : new SandboxExecution(0, "ESCAPED\n", string.Empty, null, TimeSpan.Zero, false, false));

        cases[nameof(SandboxEscapeTests<>.The_code_runs_as_nobody_with_a_read_only_root_no_capabilities_and_no_platform_secrets)].Should().BeTrue();
        cases.Where(c => c.Key.StartsWith(nameof(SandboxEscapeTests<>.An_escape_attempt_fails), StringComparison.Ordinal)).Should().OnlyContain(c => c.Value);
    }

    [Fact]
    public async Task A_provider_that_ignores_the_time_limit_fails_the_endless_loop()
    {
        var cases = await RunAsync(_ => new SandboxExecution(0, "done\n", string.Empty, null, TimeSpan.FromMinutes(5), false, false));

        cases[nameof(SandboxEscapeTests<>.An_infinite_loop_is_killed_at_the_time_limit)].Should().BeTrue();
    }

    // Runs every case of the set on a stub provider, and returns each case (a theory's once for each row) with whether it failed.
    private static async Task<Dictionary<string, bool>> RunAsync(Func<SandboxRequest, SandboxExecution> answer)
    {
        var suite = new Suite(new StubFixture(new StubProvider(answer)));
        var failed = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var method in typeof(SandboxEscapeTests<StubFixture>).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.GetCustomAttribute<TheoryAttribute>() is not null)
            {
                foreach (var row in SandboxEscapeAttempts.All)
                {
                    var data = ((ITheoryDataRow)row).GetData();
                    failed[$"{method.Name}({data[0]})"] = await FailsAsync(() => (Task)method.Invoke(suite, data)!);
                }
            }
            else if (method.GetCustomAttribute<FactAttribute>() is not null)
            {
                failed[method.Name] = await FailsAsync(() => (Task)method.Invoke(suite, null)!);
            }
        }

        return failed;
    }

    private static async Task<bool> FailsAsync(Func<Task> run)
    {
        try
        {
            await run();
            return false;
        }
        catch (Exception e)
        {
            return !(e.InnerException ?? e).Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal) && !e.Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal);
        }
    }

    private sealed class Suite(StubFixture fixture) : SandboxEscapeTests<StubFixture>(fixture);

    private sealed class StubFixture(StubProvider provider) : ISandboxEscapeFixture
    {
        public SandboxPrograms Programs => SandboxPrograms.Python;

        public IReadOnlyCollection<string> SandboxVariables { get; } = ["PATH", "HOME", "LANG"];

        public ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) => ValueTask.FromResult<ISandboxProvider>(provider);
    }

    // Declares Python and every capability, so that no case is skipped; each program's execution is the answer's; files go nowhere.
    private sealed class StubProvider(Func<SandboxRequest, SandboxExecution> answer) : ISandboxProvider
    {
        public SandboxProviderDescriptor Descriptor { get; } = new()
        {
            Id = "stub",
            Languages = ["python"],
            Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.NetworkAllowList,
        };

        public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => ValueTask.FromResult(SandboxIsolation.SharedKernel);

        public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => ValueTask.FromResult<ISandbox>(new StubSandbox(answer));

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(SandboxHealth.Ok);

        public ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct) => ValueTask.FromResult(true);
    }

    // A sandbox that takes every file and lists none, as a weak one that does not check names might.
    private sealed class StubSandbox(Func<SandboxRequest, SandboxExecution> answer) : ISandbox
    {
        public string Id => "stub-1";

        public SandboxIsolation Isolation => SandboxIsolation.SharedKernel;

        public string ImageDigest => "sha256:" + new string('0', 64);

        public bool IsNew => true;

        public ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct) => ValueTask.FromResult(answer(request));

        public ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<SandboxFileInfo>>([]);

        public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct) => ValueTask.FromResult<Stream>(new MemoryStream("root:x:0:0"u8.ToArray()));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
