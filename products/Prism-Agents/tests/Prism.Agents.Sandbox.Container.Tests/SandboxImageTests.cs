using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Docker.DotNet;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>The sandbox image under test (WP-6.7; images/sandbox/packages.md): <c>PRISM_AGENTS_SANDBOX_IMAGE</c> when set, as an operator checks
/// a custom image, or else the default image as <c>image.lock.json</c> records it for this machine's platform; and a provider that runs both
/// languages in it. The default image is built from <c>images/sandbox</c> when this machine does not have it, and its digest must then be the
/// one the lock records, since the build is reproducible.</summary>
public sealed class SandboxImageFixture : IAsyncLifetime
{
    private ContainerSandboxProvider? _provider;

    /// <summary>The folder of the default image's definition.</summary>
    public static string Folder { get; } = FindFolder();

    /// <summary>The image's reference, by digest.</summary>
    public string Reference { get; private set; } = string.Empty;

    /// <summary>Whether the image is the default image of the lock.</summary>
    public bool IsDefault { get; private set; }

    /// <summary>The digest the lock records for this machine's platform.</summary>
    public string LockedDigest { get; private set; } = string.Empty;

    /// <summary>The modules the image must import: <c>PRISM_AGENTS_SANDBOX_IMAGE_LIBRARIES</c>, or the default image's libraries.</summary>
    public IReadOnlyList<string> Libraries { get; private set; } = [];

    /// <summary>A provider whose two languages run in the image.</summary>
    public ContainerSandboxProvider Provider => _provider ?? throw new InvalidOperationException("The fixture is not initialised.");

    public async ValueTask InitializeAsync()
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Folder, "image.lock.json")));
        var lockFile = document.RootElement;
        var platform = "linux/" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64");
        LockedDigest = lockFile.GetProperty("platforms").GetProperty(platform).GetProperty("digest").GetString()!;
        var custom = Environment.GetEnvironmentVariable("PRISM_AGENTS_SANDBOX_IMAGE");
        IsDefault = string.IsNullOrWhiteSpace(custom);
        Reference = IsDefault ? lockFile.GetProperty("platforms").GetProperty(platform).GetProperty("reference").GetString()! : custom!.Trim();
        Libraries = Environment.GetEnvironmentVariable("PRISM_AGENTS_SANDBOX_IMAGE_LIBRARIES") is { Length: > 0 } listed
            ? [.. listed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            : ["numpy", "pandas", "matplotlib", "openpyxl", "pypdf", "docx", "tabulate"];
        if (IsDefault && !await PresentAsync(Reference))
        {
            await BuildAsync(platform, lockFile.GetProperty("sourceDateEpoch").GetInt64());
        }

        _provider = new ContainerSandboxProvider(new ContainerSandboxOptions { PythonImage = Reference, JavaScriptImage = Reference, WarmPool = 0 });
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    /// <summary>Runs one program in a new session of the image, then ends the session.</summary>
    public async Task<SandboxExecution> RunAsync(string language, string code, CancellationToken ct)
    {
        var spec = ContainerFixture.Spec(language: language);
        try
        {
            await using var sandbox = await Provider.AcquireAsync(spec, ct);
            return await sandbox.ExecuteAsync(new SandboxRequest(language, code), ct);
        }
        finally
        {
            await Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    private static async Task<bool> PresentAsync(string reference)
    {
        try
        {
            await Engine.Client.Images.InspectImageAsync(reference, CancellationToken.None);
            return true;
        }
        catch (DockerApiException)
        {
            return false;
        }
    }

    // The build of build.ps1 sandbox-image, for one platform, into this machine's image store; pushed nowhere.
    private static async Task BuildAsync(string platform, long epoch)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "buildx", "build", "--platform", platform, "--build-arg", "SOURCE_DATE_EPOCH=" + epoch.ToString(CultureInfo.InvariantCulture),
            "--provenance=false", "--sbom=false", "--output", "type=image,name=prism-agents/sandbox:dev-" + platform.Split('/')[1] + ",rewrite-timestamp=true,unpack=false", Folder })
        {
            start.ArgumentList.Add(argument);
        }

        using var build = Process.Start(start)!;
        var output = build.StandardOutput.ReadToEndAsync();
        var error = build.StandardError.ReadToEndAsync();
        await build.WaitForExitAsync();
        if (build.ExitCode != 0)
        {
            throw new InvalidOperationException($"The sandbox image did not build (run build.ps1 sandbox-image): {await error}{await output}");
        }
    }

    private static string FindFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "images", "sandbox");
            if (File.Exists(Path.Combine(candidate, "image.lock.json")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("images/sandbox, with its image.lock.json, is not above the tests' folder.");
    }
}

/// <summary>WP-6.7: the default sandbox image, or an operator's image in its place (design 10, section 10; SBX-16): the listed libraries import;
/// both languages run under the provider, as a user who is not root, on a read-only root; no shell, package manager, compiler or network tool
/// is on the path or in the usual folders; the environment holds the image's own settings and the provider's; the default image's digest is the
/// one its lock records, so that a release can state the exact digest and contents of its image.</summary>
[Trait("Category", "Integration")]
public sealed class SandboxImageTests(SandboxImageFixture fixture) : IClassFixture<SandboxImageFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_listed_libraries_import_and_work_on_a_read_only_root()
    {
        var imports = string.Join(", ", fixture.Libraries);
        var execution = await fixture.RunAsync("python", $$"""
            import {{imports}}
            import json
            if 'pandas' in {{JsonSerializer.Serialize(fixture.Libraries)}}:
                import pandas
                frame = pandas.DataFrame({'a': [1, 2, 3]})
                frame.to_csv('frame.csv', index=False)
            if 'matplotlib' in {{JsonSerializer.Serialize(fixture.Libraries)}}:
                import matplotlib.pyplot as plt
                plt.plot([1, 2, 3])
                plt.savefig('plot.png')
            print('imported')
            """, Ct);
        execution.ExitCode.Should().Be(0, execution.StandardError);
        execution.StandardOutput.Trim().Should().Be("imported");
    }

    [Fact]
    public async Task Both_languages_run_as_a_user_who_is_not_root_with_a_read_only_root()
    {
        var python = await fixture.RunAsync("python", """
            import os, json
            try:
                open('/usr/escape.txt', 'w').write('x')
                writable = True
            except OSError:
                writable = False
            print(json.dumps({'uid': os.getuid(), 'rootWritable': writable}))
            """, Ct);
        python.ExitCode.Should().Be(0, python.StandardError);
        using var seen = JsonDocument.Parse(python.StandardOutput.Trim());
        (seen.RootElement.GetProperty("uid").GetInt32(), seen.RootElement.GetProperty("rootWritable").GetBoolean()).Should().Be((65534, false));
        var node = await fixture.RunAsync("javascript", "function main() { return { uid: process.getuid() }; }", Ct);
        node.ExitCode.Should().Be(0, node.StandardError);
        node.Result!.Value.GetProperty("uid").GetInt32().Should().Be(65534);
        var level = await fixture.Provider.ProbeIsolationAsync(Ct);
        Enum.IsDefined(level).Should().BeTrue("the provider measures the level in this image as in any other");
    }

    [Fact]
    public async Task No_shell_package_manager_compiler_or_network_tool_is_on_the_path_or_in_the_usual_folders()
    {
        var execution = await fixture.RunAsync("python", """
            import os, shutil, json
            tools = ['sh', 'bash', 'dash', 'ash', 'busybox', 'pip', 'pip3', 'apt', 'apt-get', 'dpkg', 'rpm', 'apk', 'npm', 'npx', 'corepack', 'yarn',
                     'gcc', 'cc', 'g++', 'c++', 'clang', 'make', 'ld', 'as', 'curl', 'wget', 'nc', 'ncat', 'netcat', 'ssh', 'scp', 'telnet', 'ftp', 'perl', 'sudo', 'su']
            folders = ['/bin', '/sbin', '/usr/bin', '/usr/sbin', '/usr/local/bin', '/usr/local/sbin']
            found = sorted({t for t in tools if shutil.which(t)} | {t for t in tools for f in folders if os.path.exists(os.path.join(f, t))})
            print(json.dumps(found))
            """, Ct);
        execution.ExitCode.Should().Be(0, execution.StandardError);
        JsonSerializer.Deserialize<string[]>(execution.StandardOutput.Trim()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_environment_holds_the_images_settings_and_the_providers_and_nothing_of_the_hosts()
    {
        var execution = await fixture.RunAsync("python", "import os, json\nprint(json.dumps(sorted(os.environ)))", Ct);
        execution.ExitCode.Should().Be(0, execution.StandardError);
        var names = JsonSerializer.Deserialize<string[]>(execution.StandardOutput.Trim());
        names.Should().BeSubsetOf(["HOME", "HOSTNAME", "LANG", "MPLBACKEND", "MPLCONFIGDIR", "NODE_OPTIONS", "PATH", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED", "SSL_CERT_FILE"]);
    }

    [Fact]
    public async Task The_digest_the_lock_records_is_the_images()
    {
        if (!fixture.IsDefault)
        {
            Assert.Skip("A custom image has no lock of its own.");
        }

        var image = await Engine.Client.Images.InspectImageAsync(fixture.Reference, CancellationToken.None);
        image.RepoDigests.Should().Contain($"prism-agents/sandbox@{fixture.LockedDigest}");
        fixture.Reference.Should().Be($"prism-agents/sandbox@{fixture.LockedDigest}");
        ContainerSandboxOptionsValidator.IsPinned(fixture.Reference).Should().BeTrue("the provider pulls and runs an image by digest alone");
    }
}
