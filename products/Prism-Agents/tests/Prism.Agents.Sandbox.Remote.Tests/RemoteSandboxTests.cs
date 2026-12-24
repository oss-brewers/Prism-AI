using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Agents.Testing.Sandbox;
using Prism.Gateway.Hosting;
using static Prism.Agents.Sandbox.Remote.Tests.RemoteRig;

namespace Prism.Agents.Sandbox.Remote.Tests;

/// <summary>WP-6.5: the remote provider (design 10, section 8.3; SBX-13): it executes, streams files and times out against the executor; a
/// connection lost during an execution is a failed execution and is not retried; an authentication failure is a clear error; an address the
/// outbound guard blocks is refused; a busy executor is a retryable failure in which nothing ran; a request that needs a control the executor
/// lacks is refused before anything is sent; the level is the executor's claim, as far as it is trusted.</summary>
[Trait("Category", "Component")]
public sealed class RemoteSandboxTests
{
    [Fact]
    public async Task It_executes_streams_files_in_and_out_and_times_out_against_the_executor()
    {
        await using var executor = await ExecutorServer.StartAsync();
        using var provider = Provider(executor.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(SandboxLimits.Default with { OutputBytes = 64 }), Ct);
        (sandbox.IsNew, sandbox.Isolation).Should().Be((true, SandboxIsolation.UserSpaceKernel));

        var content = Encoding.UTF8.GetBytes("streamed in");
        await sandbox.CopyInAsync("in.txt", new MemoryStream(content), content.Length, Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "read in.txt\nwrite out.txt streamed out"), Ct)).StandardOutput.Should().Contain("streamed in");
        (await sandbox.ListOutputAsync(Ct)).Select(f => f.Name).Should().Contain(["in.txt", "out.txt"]);
        await using (var output = await sandbox.CopyOutAsync("out.txt", Ct))
        {
            (await new StreamReader(output).ReadToEndAsync(Ct)).Should().Be("streamed out");
        }

        var flood = await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "flood 500"), Ct);
        (flood.OutputTruncated, flood.StandardOutput.Length).Should().Be((true, 64));
        flood.LimitsReached.Should().Contain(nameof(SandboxLimits.OutputBytes));

        var slow = await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "sleep") { TimeLimit = TimeSpan.FromMilliseconds(300) }, Ct);
        (slow.TimedOut, slow.ExitCode).Should().Be((true, 137));
        slow.LimitsReached.Should().Contain(nameof(SandboxLimits.WallClock));
        sandbox.ImageDigest.Should().StartWith("sha256:");

        (await provider.CheckHealthAsync(Ct)).Healthy.Should().BeTrue();
    }

    [Fact]
    public async Task A_session_is_kept_between_acquisitions_and_ended_on_request()
    {
        await using var executor = await ExecutorServer.StartAsync();
        using var provider = Provider(executor.Address);
        var spec = Spec();
        await using (var first = await provider.AcquireAsync(spec, Ct))
        {
            await first.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write kept.txt yes"), Ct);
        }

        await using (var again = await provider.AcquireAsync(spec, Ct))
        {
            again.IsNew.Should().BeFalse();
            (await again.ListOutputAsync(Ct)).Select(f => f.Name).Should().Contain("kept.txt");
        }

        (await provider.EndSessionAsync(spec.Tenant, spec.Session, Ct)).Should().BeTrue();
        await using var after = await provider.AcquireAsync(spec, Ct);
        after.IsNew.Should().BeTrue("the session's sandbox went with its files");
    }

    [Fact]
    public async Task A_lost_connection_during_an_execution_is_a_failed_execution_and_is_not_retried()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), (context, _) =>
        {
            context.Abort();
            return Task.CompletedTask;
        });
        using var provider = Provider(stub.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print once"), Ct);
        var failure = (await run.Should().ThrowAsync<PermanentPortException>()).Which;
        failure.Retryable.Should().BeFalse();
        failure.Message.Should().Contain("may have run").And.Contain("not sent again");
        stub.Requests.Count(r => r.Path == "/execute").Should().Be(1, "an execution is sent once");
    }

    [Fact]
    public async Task An_answer_that_does_not_come_within_the_limit_and_the_margin_is_a_failure_and_is_not_retried()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), async (context, _) => await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted));
        using var provider = Provider(stub.Address, o => o.ExecutionMargin = TimeSpan.FromMilliseconds(200));
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print slow") { TimeLimit = TimeSpan.FromMilliseconds(300) }, Ct);
        (await run.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("did not answer").And.Contain("may have run");
        stub.Requests.Count(r => r.Path == "/execute").Should().Be(1);
    }

    [Fact]
    public async Task An_authentication_failure_is_a_clear_error()
    {
        await using var executor = await ExecutorServer.StartAsync();
        using var provider = Provider(executor.Address, token: "a-token-the-executor-does-not-know-at-all");
        var probe = async () => await provider.ProbeIsolationAsync(Ct);
        var failure = (await probe.Should().ThrowAsync<AuthenticationPortException>()).Which;
        failure.Message.Should().Contain("401").And.Contain("TokenSecret").And.NotContain("a-token-the-executor");
        (await provider.CheckHealthAsync(Ct)).Healthy.Should().BeFalse();
        executor.Fake.Acquired.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://127.0.0.1:9/")]
    public async Task An_address_the_outbound_guard_blocks_is_refused(string url)
    {
        using var provider = Provider(new Uri(url), guard: Guard(loopback: false));
        var probe = async () => await provider.ProbeIsolationAsync(Ct);
        (await probe.Should().ThrowAsync<OutboundBlockedException>()).Which.Error.Retryable.Should().BeFalse();
    }

    [Fact]
    public void A_plain_http_address_without_the_providers_own_setting_is_refused_when_the_provider_is_made()
    {
        var make = () => Provider(new Uri("http://executor.example/"), o => o.AllowPlainHttp = false, guard: Guard(loopback: false));

        make.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle(e => e.Setting == "Prism:Agents:Sandbox:Remote:Url")
            .Which.Fix.Should().Contain("AllowPlainHttp");
    }

    [Fact]
    public async Task The_providers_own_setting_allows_plain_http_to_the_executor_alone_while_the_guard_requires_TLS_of_every_other_client()
    {
        // R-16: the executor's plain http is the provider's setting, not the guard's switch for every connection; R-18: its private host is listed
        // for the purpose sandbox, which http_fetch does not share.
        await using var executor = await ExecutorServer.StartAsync();
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Http.Outbound.AllowedHostsByPurpose["sandbox"] = ["127.0.0.1"]);
        var guard = services.BuildServiceProvider().GetRequiredService<IGuardedHttpClientFactory>();
        guard.Options.RequireTls.Should().BeTrue();
        using var provider = Provider(executor.Address, o => o.AllowPlainHttp = true, guard: guard);

        (await provider.ProbeIsolationAsync(Ct)).Should().Be(SandboxIsolation.UserSpaceKernel);
        await using (var sandbox = await provider.AcquireAsync(Spec(), Ct))
        {
            (await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print hello"), Ct)).ExitCode.Should().Be(0);
        }

        using var fetch = guard.CreateClient("http_fetch");
        var plain = await FluentActions.Awaiting(() => fetch.GetAsync(new Uri(executor.Address, "health"), Ct)).Should().ThrowAsync<OutboundBlockedException>();
        plain.Which.Reason.Should().Be(OutboundBlockReason.TlsRequired, "no other client of the guard gains plain http to the executor");
        using var tls = guard.CreateClient("http_fetch");
        var address = await FluentActions.Awaiting(() => tls.GetAsync(new UriBuilder(executor.Address) { Scheme = "https" }.Uri, Ct)).Should().ThrowAsync<OutboundBlockedException>();
        address.Which.Reason.Should().Be(OutboundBlockReason.Address, "the executor's host is listed for the sandbox alone");
    }

    [Fact]
    public async Task An_executor_on_plain_http_is_named_in_the_start_up_log_and_one_on_https_is_not()
    {
        static async Task<List<PlainTextConnection>> ReportedAsync(string url, bool allow)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Prism:Agents:Sandbox:Remote:Url"] = url,
                ["Prism:Agents:Sandbox:Remote:AllowPlainHttp"] = allow ? "true" : "false",
            }).Build();
            var services = new ServiceCollection();
            services.AddPrismAgents(_ => { }).AddRemoteSandbox(configuration).AddRemoteSandbox(configuration);
            await using var built = services.BuildServiceProvider();
            return [.. built.GetServices<IPlainTextConnectionSource>().SelectMany(s => s.PlainTextConnections())];
        }

        (await ReportedAsync("http://executor.internal:8080/", allow: true)).Should().Equal(
            new PlainTextConnection("The remote sandbox executor", "http://executor.internal:8080", "Prism:Agents:Sandbox:Remote:AllowPlainHttp"));
        (await ReportedAsync("https://executor.internal:8443/", allow: true)).Should().BeEmpty("an https executor uses TLS whatever the setting");
    }

    [Fact]
    public async Task A_busy_executor_is_a_retryable_failure_in_which_nothing_ran()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), async (context, _) =>
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "3";
            await context.Response.WriteAsJsonAsync(new { error = "The executor is busy.", code = "busy" });
        });
        using var provider = Provider(stub.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print busy"), Ct);
        var failure = (await run.Should().ThrowAsync<ThrottledPortException>()).Which;
        (failure.Retryable, failure.RetryAfter).Should().Be((true, TimeSpan.FromSeconds(3)));
        failure.Message.Should().Contain("nothing ran");
        stub.Requests.Count(r => r.Path == "/execute").Should().Be(1, "the provider leaves the retry to its caller");
    }

    [Fact]
    public async Task A_failure_of_the_executor_during_an_execution_is_permanent_and_one_before_it_is_transient()
    {
        await using var failing = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), async (context, _) =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new { error = "The executor failed.", code = "failed" });
        });
        using var provider = Provider(failing.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print x"), Ct);
        (await run.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("may have run");

        await using var unavailable = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), async (context, _) =>
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { error = "No engine.", code = "unavailable" });
        });
        using var other = Provider(unavailable.Address);
        await using var second = await other.AcquireAsync(Spec(), Ct);
        var again = async () => await second.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print x"), Ct);
        (await again.Should().ThrowAsync<TransientPortException>()).Which.Message.Should().Contain("Nothing ran");
    }

    [Fact]
    public async Task A_request_that_needs_a_control_the_executor_lacks_is_refused_before_anything_is_sent()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(processes: 16));
        using var provider = Provider(stub.Address);
        var limits = async () => await provider.AcquireAsync(Spec(), Ct);
        var refusal = (await limits.Should().ThrowAsync<AgentException>()).Which;
        (refusal.Error.Code, refusal.Error.Metadata!["control"]).Should().Be((AgentErrorCodes.SandboxControlUnavailable, "limits.processes"));
        var network = async () => await provider.AcquireAsync(Spec(SandboxLimits.Default with { Processes = 16 }, network: new SandboxNetwork { Destinations = [new SandboxDestination("example.org", 443)] }), Ct);
        (await network.Should().ThrowAsync<AgentException>()).Which.Error.Metadata!["control"].Should().Be("network.allowList");
        var language = async () => await provider.AcquireAsync(Spec(SandboxLimits.Default with { Processes = 16 }) with { Language = "cobol" }, Ct);
        (await language.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("cobol", "a language the executor does not run is refused for good");
        stub.Requests.Should().OnlyContain(r => r.Path == "/capabilities", "nothing but the question of what the executor offers was sent");
    }

    [Fact]
    public async Task A_refusal_of_the_executor_names_the_control()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(), async (context, _) =>
        {
            context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await context.Response.WriteAsJsonAsync(new { error = "No such control.", code = "control_unavailable", control = "limits.cpuTimeMs" });
        });
        using var provider = Provider(stub.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var run = async () => await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print x"), Ct);
        (await run.Should().ThrowAsync<AgentException>()).Which.Error.Metadata!["control"].Should().Be("limits.cpuTimeMs");
    }

    [Theory]
    [InlineData(SandboxIsolation.SharedKernel, "user-space-kernel", SandboxIsolation.SharedKernel)]
    [InlineData(SandboxIsolation.UserSpaceKernel, "user-space-kernel", SandboxIsolation.UserSpaceKernel)]
    [InlineData(SandboxIsolation.VirtualMachine, "user-space-kernel", SandboxIsolation.UserSpaceKernel)]
    [InlineData(SandboxIsolation.VirtualMachine, "a-level-of-tomorrow", SandboxIsolation.SharedKernel)]
    public async Task The_level_is_the_executors_claim_as_far_as_it_is_trusted(SandboxIsolation trusted, string claimed, SandboxIsolation reported)
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(isolation: claimed));
        using var provider = Provider(stub.Address, o => o.TrustedIsolation = trusted);
        (await provider.ProbeIsolationAsync(Ct)).Should().Be(reported);
    }

    [Fact]
    public async Task A_file_above_the_limit_is_refused_before_it_is_sent_and_a_name_that_leaves_the_work_folder_too()
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities());
        using var provider = Provider(stub.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(SandboxLimits.Default with { FileBytes = 4 }), Ct);
        var big = async () => await sandbox.CopyInAsync("big.bin", new MemoryStream(new byte[8]), 8, Ct);
        await big.Should().ThrowAsync<PermanentPortException>();
        var escape = async () => await sandbox.CopyInAsync("../escape.txt", new MemoryStream(new byte[1]), 1, Ct);
        await escape.Should().ThrowAsync<PermanentPortException>();
        stub.Requests.Should().NotContain(r => r.Method == "PUT");
    }

    [Fact]
    public async Task Without_sessions_files_travel_inline_and_nothing_is_kept()
    {
        await using var executor = await ExecutorServer.StartAsync(new FakeSandboxProvider(capabilities: SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput));
        using var provider = Provider(executor.Address);
        await provider.ProbeIsolationAsync(Ct);
        provider.Descriptor.Capabilities.Should().Be(SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        var content = Encoding.UTF8.GetBytes("inline");
        await sandbox.CopyInAsync("in.txt", new MemoryStream(content), content.Length, Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "read in.txt\nwrite out.txt back"), Ct)).StandardOutput.Should().Contain("inline");
        (await sandbox.ListOutputAsync(Ct)).Select(f => f.Name).Should().Contain("out.txt");
        await using var output = await sandbox.CopyOutAsync("out.txt", Ct);
        (await new StreamReader(output).ReadToEndAsync(Ct)).Should().Be("back");
        (await provider.EndSessionAsync(new Tenancy.TenantId("acme"), SessionId.New(TimeProvider.System), Ct)).Should().BeFalse("a provider that keeps nothing has nothing to end");
    }

    [Fact]
    public async Task Registration_reads_the_settings_and_validates_them_when_the_host_starts()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Remote:Url"] = "https://executor.internal:8443",
            ["Prism:Agents:Sandbox:Remote:TokenSecret"] = TokenSecret,
            ["Prism:Agents:Sandbox:Remote:AllowProtocol10"] = "true",
            ["Prism:Agents:Sandbox:Remote:TrustedIsolation"] = "UserSpaceKernel",
            ["Prism:Agents:Sandbox:Remote:ExecutionMargin"] = "00:00:45",
            ["Prism:Agents:Sandbox:Remote:CapabilitiesLifetime"] = "00:01:00",
            ["Prism:Agents:Sandbox:Remote:Languages:0"] = "python",
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton(Secrets());
        services.AddPrismAgents(_ => { }).AddRemoteSandbox(configuration).AddRemoteSandbox(configure: o => o.ExecutionMargin = TimeSpan.FromSeconds(50));
        await using var built = services.BuildServiceProvider();
        var provider = built.GetServices<ISandboxProvider>().OfType<RemoteSandboxProvider>().Should().ContainSingle().Which;
        (provider.Options.Url!.Host, provider.Options.AllowProtocol10, provider.Options.TrustedIsolation, provider.Options.ExecutionMargin, provider.Options.CapabilitiesLifetime)
            .Should().Be(("executor.internal", true, SandboxIsolation.UserSpaceKernel, TimeSpan.FromSeconds(50), TimeSpan.FromMinutes(1)));
        provider.Descriptor.Languages.Should().Equal("python");
        provider.Descriptor.Endpoint.Should().Be("https://executor.internal:8443");

        var invalid = new ServiceCollection();
        invalid.AddPrismAgents(_ => { }).AddRemoteSandbox(new ConfigurationBuilder().Build(), o => o.TrustedIsolation = SandboxIsolation.None);
        await using var broken = invalid.BuildServiceProvider();
        var resolve = () => broken.GetRequiredService<IOptions<RemoteSandboxOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("Url").And.Contain("TrustedIsolation");
        var noSecrets = () => new RemoteSandboxProvider(new RemoteSandboxOptions { Url = new Uri("https://e.example"), TokenSecret = "x" }, Guard());
        noSecrets.Should().Throw<AgentConfigurationException>().Which.Message.Should().Contain("secret provider");
    }
}
