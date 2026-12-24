using System.Text;
using Microsoft.Extensions.Configuration;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.2: what the platform supports (design 10, section 7; NFR-PRT-1): Linux every level its runtimes give; Windows and macOS, whose
/// engine runs containers in its own Linux virtual machine, the shared-kernel level only, so <c>runsc</c> is refused there with the reason; an
/// engine reached over the network is a Linux engine.</summary>
[Trait("Category", "Unit")]
public sealed class SandboxPlatformDescriptorTests
{
    [Theory]
    [InlineData("linux", false, new[] { SandboxIsolation.SharedKernel, SandboxIsolation.UserSpaceKernel, SandboxIsolation.VirtualMachine })]
    [InlineData("windows", false, new[] { SandboxIsolation.SharedKernel })]
    [InlineData("osx", false, new[] { SandboxIsolation.SharedKernel })]
    [InlineData("windows", true, new[] { SandboxIsolation.SharedKernel, SandboxIsolation.UserSpaceKernel, SandboxIsolation.VirtualMachine })]
    public void The_descriptor_of_each_platform_names_its_levels(string platform, bool remote, SandboxIsolation[] levels) =>
        SandboxPlatformDescriptor.For(platform, remote).Levels.Should().Equal(levels);

    [Theory]
    [InlineData("windows")]
    [InlineData("osx")]
    public void Runsc_where_unsupported_is_refused_with_the_reason(string platform)
    {
        var descriptor = SandboxPlatformDescriptor.For(platform);
        descriptor.Supports("runsc", out var reason).Should().BeFalse();
        reason.Should().Contain("runsc").And.Contain("UserSpaceKernel").And.Contain("virtual machine");
        descriptor.Supports("kata-runtime", out _).Should().BeFalse();
        descriptor.Supports(null, out _).Should().BeTrue("the engine's default runtime is the shared kernel");
        descriptor.Supports("runc", out var none).Should().BeTrue();
        none.Should().BeEmpty();
    }

    [Fact]
    public void On_Linux_and_on_a_remote_engine_every_runtime_is_supported()
    {
        SandboxPlatformDescriptor.For("linux").Supports("runsc", out _).Should().BeTrue();
        SandboxPlatformDescriptor.For("windows", remoteEngine: true).Supports("io.containerd.kata.v2", out _).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("npipe://./pipe/docker_engine", false)]
    [InlineData("unix:///var/run/docker.sock", false)]
    [InlineData("tcp://localhost:2375", false)]
    [InlineData("tcp://engine.example:2376", true)]
    [InlineData("https://engine.example:2376", true)]
    public void An_engine_reached_over_the_network_is_a_Linux_engine(string? endpoint, bool remote)
    {
        var current = SandboxPlatformDescriptor.Current(endpoint is null ? null : new Uri(endpoint));
        (current.Levels.Count == 3).Should().Be(remote || OperatingSystem.IsLinux());
    }
}

/// <summary>WP-6.2: the level of a runtime (design 10, section 2; SBX-3): the name bounds it, and a sandbox whose kernel is the engine host's
/// shares it, whatever its runtime is called.</summary>
[Trait("Category", "Unit")]
public sealed class ContainerRuntimeSelectorTests
{
    [Theory]
    [InlineData(null, SandboxIsolation.SharedKernel)]
    [InlineData("", SandboxIsolation.SharedKernel)]
    [InlineData("runc", SandboxIsolation.SharedKernel)]
    [InlineData("crun", SandboxIsolation.SharedKernel)]
    [InlineData("no-such-runtime", SandboxIsolation.SharedKernel)]
    [InlineData("runsc", SandboxIsolation.UserSpaceKernel)]
    [InlineData("RUNSC", SandboxIsolation.UserSpaceKernel)]
    [InlineData("runsc-debug", SandboxIsolation.UserSpaceKernel)]
    [InlineData("io.containerd.runsc.v1", SandboxIsolation.UserSpaceKernel)]
    [InlineData("kata-runtime", SandboxIsolation.VirtualMachine)]
    [InlineData("io.containerd.kata.v2", SandboxIsolation.VirtualMachine)]
    public void A_runtimes_name_stands_for_a_level(string? runtime, SandboxIsolation level) => ContainerRuntimeSelector.LevelOf(runtime).Should().Be(level);

    [Theory]
    [InlineData("runsc", "4.4.0", "6.10.14-linuxkit", SandboxIsolation.UserSpaceKernel)]
    [InlineData("runsc", "6.10.14-linuxkit", "6.10.14-linuxkit", SandboxIsolation.SharedKernel)]
    [InlineData("kata-runtime", "6.1.38", "6.8.0-45-generic", SandboxIsolation.VirtualMachine)]
    [InlineData("runc", "6.8.0", "6.8.0", SandboxIsolation.SharedKernel)]
    [InlineData("runsc", null, "6.8.0", SandboxIsolation.SharedKernel)]
    [InlineData("runsc", "4.4.0", "", SandboxIsolation.SharedKernel)]
    [InlineData("my-custom", "5.0", "6.8.0", SandboxIsolation.SharedKernel)]
    public void A_sandbox_sharing_the_hosts_kernel_is_the_shared_kernel_whatever_its_runtime(string runtime, string? sandbox, string? host, SandboxIsolation level) =>
        ContainerRuntimeSelector.Establish(runtime, sandbox, host).Should().Be(level);
}

/// <summary>WP-6.2: the provider's settings (design 10, section 7): images pinned by digest, a runtime of this platform, the pool, ages,
/// timeouts and filter; bound from <c>Prism:Agents:Sandbox:Container</c>; a provider is never made over settings that fail.</summary>
[Trait("Category", "Unit")]
public sealed class ContainerSandboxOptionsTests
{
    [Fact]
    public void The_defaults_are_valid_and_pin_both_images()
    {
        ContainerSandboxOptionsValidator.Collect(new ContainerSandboxOptions()).Should().BeEmpty();
        ContainerSandboxOptionsValidator.IsPinned(ContainerSandboxOptions.DefaultPythonImage).Should().BeTrue();
        ContainerSandboxOptionsValidator.IsPinned(ContainerSandboxOptions.DefaultJavaScriptImage).Should().BeTrue();
        new ContainerSandboxOptions().ImageOf("JavaScript").Should().Be(ContainerSandboxOptions.DefaultJavaScriptImage);
    }

    [Fact]
    public void An_image_with_a_tag_alone_is_refused_as_not_pinned_and_every_other_failure_is_listed()
    {
        var options = new ContainerSandboxOptions
        {
            PythonImage = "python:3.13-slim",
            JavaScriptImage = "node@sha256:1234",
            Runtime = "bad name!",
            Endpoint = new Uri("ftp://engine/"),
            WarmPool = 17,
            MaxAge = TimeSpan.FromDays(2),
            SweepInterval = TimeSpan.Zero,
            EngineTimeout = TimeSpan.Zero,
            SeccompProfile = "unconfined",
        };
        var errors = ContainerSandboxOptionsValidator.Collect(options);
        errors.Where(e => e.Code == AgentErrorCodes.SandboxImageNotPinned).Select(e => e.Setting).Should().Equal(
            "Prism:Agents:Sandbox:Container:PythonImage", "Prism:Agents:Sandbox:Container:JavaScriptImage");
        errors.Where(e => e.Code == AgentErrorCodes.ConfigurationInvalid).Select(e => e.Setting.Split(':')[^1]).Should().BeEquivalentTo(
            "Runtime", "Endpoint", "WarmPool", "MaxAge", "SweepInterval", "EngineTimeout", "SeccompProfile");
        var make = () => new ContainerSandboxProvider(options);
        make.Should().Throw<AgentConfigurationException>().Which.Errors.Should().HaveCount(errors.Count);
        new ContainerSandboxOptionsValidator().Validate(null, options).Failed.Should().BeTrue();
        new ContainerSandboxOptionsValidator().Validate(null, new ContainerSandboxOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void A_stricter_filter_is_accepted_and_a_runtime_the_platform_cannot_give_is_refused_here_unless_on_Linux()
    {
        ContainerSandboxOptionsValidator.Collect(new ContainerSandboxOptions { SeccompProfile = """{"defaultAction":"SCMP_ACT_ERRNO"}""" }).Should().BeEmpty();
        var runsc = ContainerSandboxOptionsValidator.Collect(new ContainerSandboxOptions { Runtime = "runsc" });
        if (OperatingSystem.IsLinux())
        {
            runsc.Should().BeEmpty();
        }
        else
        {
            runsc.Should().ContainSingle().Which.Message.Should().Contain("virtual machine");
        }
    }

    [Fact]
    public void The_section_is_read_over_the_settings_and_an_absent_key_leaves_its_setting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Container:Endpoint"] = "unix:///run/podman/podman.sock",
            ["Prism:Agents:Sandbox:Container:Runtime"] = "crun",
            ["Prism:Agents:Sandbox:Container:WarmPool"] = "3",
            ["Prism:Agents:Sandbox:Container:MaxAge"] = "00:30:00",
            ["Prism:Agents:Sandbox:Container:SweepInterval"] = "00:01:00",
            ["Prism:Agents:Sandbox:Container:EngineTimeout"] = "00:05:00",
            ["Prism:Agents:Sandbox:Container:SeccompProfile"] = "{}",
            ["Prism:Agents:Sandbox:Container:PythonImage"] = "python@sha256:" + new string('a', 64),
        }).Build();
        var options = new ContainerSandboxOptions();
        options.Bind(configuration);
        (options.Endpoint, options.Runtime, options.WarmPool, options.MaxAge, options.SweepInterval, options.EngineTimeout, options.SeccompProfile)
            .Should().Be((new Uri("unix:///run/podman/podman.sock"), "crun", 3, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), "{}"));
        options.PythonImage.Should().EndWith(new string('a', 64));
        options.JavaScriptImage.Should().Be(ContainerSandboxOptions.DefaultJavaScriptImage);
        var untouched = new ContainerSandboxOptions();
        untouched.Bind(new ConfigurationBuilder().Build());
        untouched.WarmPool.Should().Be(1);
    }

    [Fact]
    public void The_descriptor_says_what_the_provider_supports_and_the_level_its_runtime_names()
    {
        var provider = new ContainerSandboxProvider(new ContainerSandboxOptions());
        provider.Descriptor.Id.Should().Be(ContainerSandboxProvider.ProviderId);
        provider.Descriptor.Languages.Should().Equal("python", "javascript");
        provider.Descriptor.Capabilities.Should().Be(SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.NetworkAllowList,
            "sessions and the network list are WP-6.3's; host tool calls are not in version 1.0");
        provider.Descriptor.ConfiguredIsolation.Should().Be(SandboxIsolation.SharedKernel);
        provider.Options.WarmPool.Should().Be(1);
    }
}

/// <summary>WP-6.2: a file's name in the work folder cannot leave it (design 10, section 6; SBX-7).</summary>
[Trait("Category", "Unit")]
public sealed class SandboxPathTests
{
    [Theory]
    [InlineData("out.txt")]
    [InlineData("data/2026/report.csv")]
    [InlineData(".hidden")]
    [InlineData("a..b")]
    public void A_relative_path_of_plain_segments_is_accepted(string name) => SandboxPath.Check(name).Should().Be(name);

    [Theory]
    [InlineData("")]
    [InlineData("/etc/passwd")]
    [InlineData("../escape")]
    [InlineData("a/../../escape")]
    [InlineData("./x")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("a\\b")]
    [InlineData("a\u0000b")]
    [InlineData("tab\there")]
    public void A_path_that_leaves_the_work_folder_or_is_not_plain_is_refused(string name) =>
        ((Action)(() => SandboxPath.Check(name))).Should().Throw<ArgumentException>();

    [Fact]
    public void A_name_too_long_is_refused_and_the_parents_of_a_name_are_listed_outermost_first()
    {
        ((Action)(() => SandboxPath.Check(new string('a', 1025)))).Should().Throw<ArgumentException>();
        ((Action)(() => SandboxPath.Check(null))).Should().Throw<ArgumentException>();
        ((Action)(() => SandboxPath.Check(new string('a', 256)))).Should().Throw<ArgumentException>();
        SandboxPath.Parents("a/b/c.txt").Should().Equal("a/", "a/b/");
        SandboxPath.Parents("c.txt").Should().BeEmpty();
    }
}

/// <summary>WP-6.2: a stream cut at the output limit ends on a whole character (design 10, section 4).</summary>
[Trait("Category", "Unit")]
public sealed class ContainerOutputTests
{
    [Theory]
    [InlineData("abc", 3, false, "abc")]
    [InlineData("aé", 2, true, "a")]
    [InlineData("a€", 3, true, "a")]
    [InlineData("a😀", 4, true, "a")]
    [InlineData("a😀", 5, true, "a😀")]
    public void A_cut_stream_drops_a_character_cut_at_the_end(string text, int keep, bool cut, string expected)
    {
        using var bytes = new MemoryStream();
        bytes.Write(Encoding.UTF8.GetBytes(text).AsSpan(0, keep));
        ContainerOutput.Text(bytes, cut).Should().Be(expected);
    }
}

/// <summary>WP-6.3: the egress proxy's routes (design 10, section 5; SBX-5): each listed destination keeps the addresses its host resolves to that
/// the outbound guard's rule allows and that are not the deployment's, none when every address is refused or the name does not resolve; an
/// endpoint is written as a host, an address, <c>host:port</c> or a URI; the sandbox's proxy variables name the proxy.</summary>
[Trait("Category", "Unit")]
public sealed class ContainerEgressTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<System.Net.IPAddress[]> Resolve(string host, CancellationToken ct) => host switch
    {
        "public.test" => Task.FromResult<System.Net.IPAddress[]>([System.Net.IPAddress.Parse("8.8.8.8"), System.Net.IPAddress.Parse("10.0.0.1"), System.Net.IPAddress.Parse("1.1.1.1")]),
        "db.test" => Task.FromResult<System.Net.IPAddress[]>([System.Net.IPAddress.Parse("1.1.1.1")]),
        "private.test" => Task.FromResult<System.Net.IPAddress[]>([System.Net.IPAddress.Parse("192.168.1.10")]),
        _ => throw new System.Net.Sockets.SocketException(11001),
    };

    [Fact]
    public async Task A_route_keeps_the_allowed_addresses_less_the_deployments_and_none_when_every_one_is_refused()
    {
        var denied = await ContainerEgress.DeniedAsync(["tcp://db.test:2375", "", "   "], Resolve, Ct);
        denied.Should().BeEquivalentTo([System.Net.IPAddress.Parse("1.1.1.1")]);
        var network = new SandboxNetwork
        {
            Destinations = [new SandboxDestination("public.test", 443), new SandboxDestination("private.test", 443), new SandboxDestination("missing.test", 443),
                new SandboxDestination("9.9.9.9", 53), new SandboxDestination("127.0.0.1", 80), new SandboxDestination("public.test", 443)],
        };
        var routes = await ContainerEgress.RoutesAsync(network, Prism.Agents.Security.PublicAddress.IsPublic, denied, Resolve, Ct);
        routes.Select(r => (r.Host, r.Port, string.Join(",", r.Addresses))).Should().Equal(
            ("public.test", 443, "8.8.8.8"), ("private.test", 443, ""), ("missing.test", 443, ""), ("9.9.9.9", 53, "9.9.9.9"), ("127.0.0.1", 80, ""));
        ContainerEgress.RoutesJson([routes[0]]).Should().Be("""[{"host":"public.test","port":443,"addresses":["8.8.8.8"]}]""");
    }

    [Theory]
    [InlineData("db.example.com", "db.example.com")]
    [InlineData("DB.Example.com:5432", "db.example.com")]
    [InlineData("tcp://10.1.2.3:2375", "10.1.2.3")]
    [InlineData("https://[2001:db8::1]:443/x", "2001:db8::1")]
    [InlineData("[2001:db8::1]:5432", "2001:db8::1")]
    [InlineData("2001:db8::2", "2001:db8::2")]
    [InlineData("  ", null)]
    [InlineData("unix:///run/docker.sock", null)]
    public void An_endpoint_names_its_host(string endpoint, string? host) => ContainerEgress.HostOf(endpoint).Should().Be(host);

    [Fact]
    public void The_proxy_variables_name_the_proxy_and_its_container_is_hardened()
    {
        ContainerEgress.Environment("10.9.0.2").Should().Contain(["HTTPS_PROXY=http://10.9.0.2:3128", "http_proxy=http://10.9.0.2:3128"]).And.HaveCount(6);
        var proxy = ContainerEgress.ProxyParameters("python@sha256:" + new string('a', 64), "[]", "10.9.0.0/24", new Dictionary<string, string>(), "{}", "egress");
        var host = proxy.HostConfig!;
        (proxy.User, host.ReadonlyRootfs, host.NetworkMode).Should().Be(("65533:65533", true, "egress"));
        host.CapDrop.Should().Equal("ALL");
        host.SecurityOpt.Should().Equal("no-new-privileges", "seccomp={}");
        proxy.Cmd.Skip(proxy.Cmd.Count - 2).Should().Equal("[]", "10.9.0.0/24");
    }
}

/// <summary>WP-9.4, R-12 and R-13: the room of the container provider and the size of a sandbox's volume are read from the section and validated
/// with their fixes; a sized volume names the work folder's size to the local driver, and an unsized one names nothing.</summary>
[Trait("Category", "Unit")]
public sealed class ContainerRoomAndVolumeTests
{
    [Fact]
    public void The_room_and_the_sized_volume_are_read_from_the_section_and_default_to_a_bounded_room_and_an_unsized_volume()
    {
        var defaults = new ContainerSandboxOptions();
        (defaults.MaxSandboxes, defaults.MaxSandboxesPerTenant, defaults.SizedWorkVolume).Should().Be((32, 8, false));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Container:MaxSandboxes"] = "100",
            ["Prism:Agents:Sandbox:Container:MaxSandboxesPerTenant"] = "10",
            ["Prism:Agents:Sandbox:Container:SizedWorkVolume"] = "true",
        }).Build();
        var options = new ContainerSandboxOptions();
        options.Bind(configuration);
        (options.MaxSandboxes, options.MaxSandboxesPerTenant, options.SizedWorkVolume).Should().Be((100, 10, true));
        ContainerSandboxOptionsValidator.Collect(options).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 1, "MaxSandboxes")]
    [InlineData(1025, 8, "MaxSandboxes")]
    [InlineData(4, 0, "MaxSandboxesPerTenant")]
    [InlineData(4, 5, "MaxSandboxesPerTenant")]
    public void A_room_out_of_bounds_is_refused_with_its_setting_and_its_fix(int most, int perTenant, string setting)
    {
        var errors = ContainerSandboxOptionsValidator.Collect(new ContainerSandboxOptions { MaxSandboxes = most, MaxSandboxesPerTenant = perTenant });
        var error = errors.Should().ContainSingle(e => e.Setting == "Prism:Agents:Sandbox:Container:" + setting).Which;
        error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
        error.Fix.Should().StartWith("Set it from 1 to");
    }

    [Fact]
    public void A_sized_volume_names_the_work_folders_size_to_the_local_driver_and_an_unsized_one_names_nothing()
    {
        var labels = new Dictionary<string, string> { [ContainerHardening.Label] = "1" };
        var limits = SandboxLimits.Default with { WorkDiskBytes = 8L * 1024 * 1024 };
        var sized = ContainerSandboxProvider.VolumeParameters("v1", labels, limits, sized: true);
        sized.Name.Should().Be("v1");
        sized.Driver.Should().BeNullOrEmpty("the local driver, the engine's default, is the one whose size option a quota holds");
        sized.DriverOpts.Should().Equal(new Dictionary<string, string> { ["size"] = "8388608" });
        sized.Labels.Should().Contain(ContainerHardening.Label, "1");
        ContainerSandboxProvider.VolumeParameters("v2", labels, limits, sized: false).DriverOpts.Should().BeNullOrEmpty();
    }
}
