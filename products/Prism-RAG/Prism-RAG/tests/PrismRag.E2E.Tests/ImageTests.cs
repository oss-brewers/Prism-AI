using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The images of a release, for both architectures (WP-9.7), built by <c>./build.ps1 images</c> with
/// <c>PRISM_RAG_IMAGE_PLATFORMS=linux-x64,linux-arm64</c> when one of them, or its bill of materials, is missing; and a
/// PostgreSQL of their own on a network of their own, both removed afterwards.
/// </summary>
public sealed class ImageFixture : IAsyncLifetime
{
    /// <summary>The images of a release.</summary>
    public static IReadOnlyList<string> Names { get; } = ["api", "worker", "migrator", "cli", "sandbox-executor"];

    /// <summary>The architectures every image is built for.</summary>
    public static IReadOnlyList<string> Architectures { get; } = ["amd64", "arm64"];

    private readonly string _suffix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
    private readonly DirectoryInfo _secrets = Directory.CreateTempSubdirectory("prismrag-images-");
    private readonly List<string> _containers = [];

    public string Version { get; } = Environment.GetEnvironmentVariable("PRISM_RAG_VERSION") ?? "0.1.0";

    public string Network => $"prismrag-images-{_suffix}";

    /// <summary>The folder of the bills of materials and the scan reports.</summary>
    public string Artifacts { get; } = Path.Combine(ComposeFixture.SolutionRoot(), "artifacts", "images");

    public async ValueTask InitializeAsync()
    {
        if (!await AllPresentAsync())
        {
            await BuildAsync();
        }

        if (!OperatingSystem.IsWindows())
        {
            // A temporary folder is its maker's alone, and the images run as a user of their own (D-R1-82).
            File.SetUnixFileMode(_secrets.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        await File.WriteAllTextAsync(Path.Combine(_secrets.FullName, "postgres_password"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        await File.WriteAllTextAsync(Path.Combine(_secrets.FullName, "key_encryption_key"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        await File.WriteAllTextAsync(Path.Combine(_secrets.FullName, "bootstrap_token"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        (await ComposeFixture.DockerAsync(["network", "create", Network])).ExitCode.Should().Be(0);
        var postgres = await RunAsync("postgres", "-d", "--network-alias", "postgres", "-e", "POSTGRES_DB=prismrag", "-e", "POSTGRES_USER=prismrag_owner",
            "-e", "POSTGRES_PASSWORD_FILE=/run/secrets/postgres_password", "-v", $"{_secrets.FullName}:/run/secrets:ro", "pgvector/pgvector:pg17",

            // An API and a worker for each architecture, each with its pools and listeners, ran out of the default 100 (D-R1-37).
            "-c", "max_connections=300");
        postgres.ExitCode.Should().Be(0, postgres.Output);
        var deadline = TimeProvider.System.GetUtcNow().AddMinutes(2);
        while ((await ComposeFixture.DockerAsync(["exec", Container("postgres"), "pg_isready", "-U", "prismrag_owner", "-d", "prismrag"])).ExitCode != 0)
        {
            TimeProvider.System.GetUtcNow().Should().BeBefore(deadline, "PostgreSQL starts within two minutes");
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var container in _containers)
        {
            await ComposeFixture.DockerAsync(["rm", "-f", "-v", container]);
        }

        await ComposeFixture.DockerAsync(["network", "rm", Network]);
        _secrets.Delete(recursive: true);
    }

    /// <summary>The name of a container of this fixture.</summary>
    public string Container(string name) => $"prismrag-images-{_suffix}-{name}";

    /// <summary>
    /// Runs a container of this fixture on its network, hardened as the deployments run them: a read-only root filesystem
    /// with a temporary folder, no capabilities, no new privileges, and the secrets as files.
    /// </summary>
    public Task<CommandResult> RunHardenedAsync(string name, string image, string architecture, params string[] options) =>
        RunAsync(name, ["--platform", $"linux/{architecture}", "--read-only", "--tmpfs", "/tmp", "--cap-drop", "ALL", "--security-opt", "no-new-privileges:true",
            "-v", $"{_secrets.FullName}:/run/secrets:ro",
            "-e", "Prism__Rag__Database__Host=postgres", "-e", "Prism__Rag__Database__Name=prismrag", "-e", "Prism__Rag__Database__OwnerUser=prismrag_owner",
            "-e", "Prism__Rag__Database__PasswordFile=/run/secrets/postgres_password", .. options, $"prismrag/{image}:{Version}-{architecture}"]);

    /// <summary>Runs a container of this fixture on its network; it is removed with the fixture.</summary>
    public Task<CommandResult> RunAsync(string name, params string[] arguments)
    {
        _containers.Add(Container(name));
        return ComposeFixture.DockerAsync(["run", "--name", Container(name), "--network", Network, .. arguments]);
    }

    /// <summary>Waits until a host's own health check (<c>--healthcheck</c>) passes in its container.</summary>
    public async Task<bool> HealthyAsync(string name, string assembly, TimeSpan within)
    {
        var deadline = TimeProvider.System.GetUtcNow() + within;
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            if ((await ComposeFixture.DockerAsync(["exec", Container(name), "dotnet", assembly, "--healthcheck"])).ExitCode == 0)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromSeconds(3));
        }

        return false;
    }

    /// <summary>The bill of materials of an image, as the build wrote it.</summary>
    public string BillOfMaterials(string image, string architecture) => Path.Combine(Artifacts, "sbom", $"{image}-{Version}-{architecture}.spdx.json");

    private async Task<bool> AllPresentAsync()
    {
        foreach (var image in Names)
        {
            foreach (var architecture in Architectures)
            {
                if (!File.Exists(BillOfMaterials(image, architecture)) || (await ComposeFixture.DockerAsync(["image", "inspect", $"prismrag/{image}:{Version}-{architecture}"])).ExitCode != 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static async Task BuildAsync()
    {
        var start = new ProcessStartInfo("pwsh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = ComposeFixture.SolutionRoot() };
        foreach (var argument in new[] { "-NoProfile", "-File", "build.ps1", "images", "-Configuration", "Release" })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["PRISM_RAG_IMAGE_PLATFORMS"] = "linux-x64,linux-arm64";
        using var build = Process.Start(start) ?? throw new InvalidOperationException("pwsh did not start.");
        var output = build.StandardOutput.ReadToEndAsync();
        var error = build.StandardError.ReadToEndAsync();
        await build.WaitForExitAsync();
        build.ExitCode.Should().Be(0, $"./build.ps1 images builds every image for both architectures: {await output}{await error}");
    }
}

/// <summary>The image tests share the images and their PostgreSQL, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class ImageCollection : ICollectionFixture<ImageFixture>
{
    public const string Name = "Release images";
}

/// <summary>
/// <c>ImageTests</c> (WP-9.7, NFR-PORT-008, NFR-SEC-013): every image of a release runs as a non-root user; the migrator and
/// the hosts run with a read-only root filesystem, no capabilities and no new privileges; the image scan finds no high or
/// critical vulnerability; each image has its bill of materials; and the images of both architectures start, the arm64
/// ones under the engine's emulation on an x64 machine.
/// </summary>
[Trait("Category", "E2E")]
[Collection(ImageCollection.Name)]
public sealed class ImageTests(ImageFixture fixture)
{
    public static TheoryData<string, string> Images => [.. ImageFixture.Names.SelectMany(image => ImageFixture.Architectures.Select(architecture => (image, architecture)))];

    public static TheoryData<string> Architectures => [.. ImageFixture.Architectures];

    [Theory]
    [MemberData(nameof(Images))]
    public async Task Every_image__runs_as_a_non_root_user(string image, string architecture)
    {
        var inspected = await ComposeFixture.DockerAsync(["image", "inspect", "--format", "{{.Config.User}}|{{.Architecture}}", $"prismrag/{image}:{fixture.Version}-{architecture}"]);
        var parts = inspected.Output.Trim().Split('|');

        inspected.ExitCode.Should().Be(0, inspected.Output);
        parts[0].Should().NotBeNullOrEmpty().And.NotBe("root").And.NotBe("0").And.NotStartWith("0:");
        parts[1].Should().Be(architecture);
    }

    [Theory]
    [MemberData(nameof(Images))]
    public async Task Every_image__has_its_bill_of_materials(string image, string architecture)
    {
        var path = fixture.BillOfMaterials(image, architecture);

        File.Exists(path).Should().BeTrue($"./build.ps1 images writes {path}");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("spdxVersion").GetString().Should().StartWith("SPDX-");
        var packages = document.RootElement.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("name").GetString()).ToArray();
        // The CLI's assembly is named after its command, prismrag (D-R1-38).
        packages.Should().Contain(name => name!.StartsWith("PrismRag.", StringComparison.Ordinal) || name == "prismrag", "the bill lists the application's own assemblies");
        packages.Length.Should().BeGreaterThan(20, "the bill lists the packages of the application and of the base image");
    }

    [Theory]
    [MemberData(nameof(Images))]
    public async Task The_scan_of_every_image__finds_no_high_or_critical_vulnerability(string image, string architecture)
    {
        // The image itself, saved as an archive: from the bill of materials the scanner finds no operating system, so it
        // would miss the distribution's packages (D-R1-44).
        var archive = $"scan-{image}-{fixture.Version}-{architecture}.tar";
        var saved = await ComposeFixture.DockerAsync(["image", "save", "--output", Path.Combine(fixture.Artifacts, archive), $"prismrag/{image}:{fixture.Version}-{architecture}"]);
        saved.ExitCode.Should().Be(0, saved.Output);
        CommandResult scan;
        try
        {
            scan = await ComposeFixture.DockerAsync(["run", "--rm", "-v", $"{fixture.Artifacts}:/work", "-e", "TRIVY_CACHE_DIR=/work/trivy-cache", TrivyImage(),
                "image", "--quiet", "--format", "json", "--severity", "HIGH,CRITICAL", "--input", $"/work/{archive}"]);
        }
        finally
        {
            File.Delete(Path.Combine(fixture.Artifacts, archive));
        }

        scan.ExitCode.Should().Be(0, scan.Output);
        using var report = JsonDocument.Parse(scan.Output[scan.Output.IndexOf('{', StringComparison.Ordinal)..]);
        var findings = (report.RootElement.TryGetProperty("Results", out var results) ? results.EnumerateArray() : default)
            .SelectMany(result => result.TryGetProperty("Vulnerabilities", out var vulnerabilities) ? vulnerabilities.EnumerateArray() : default)
            .Select(finding => $"{finding.GetProperty("Severity").GetString()} {finding.GetProperty("VulnerabilityID").GetString()} in {finding.GetProperty("PkgName").GetString()} {finding.GetProperty("InstalledVersion").GetString()}")
            .ToArray();
        var classes = (report.RootElement.TryGetProperty("Results", out var all) ? all.EnumerateArray() : default)
            .Select(result => result.TryGetProperty("Class", out var kind) ? kind.GetString() : null)
            .ToArray();

        classes.Should().Contain("os-pkgs", "the scan covers the distribution's packages as well as the application's");
        findings.Should().BeEmpty("an image of a release has no high or critical vulnerability (NFR-PORT-008)");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task The_migrator_and_the_hosts__start_with_a_read_only_root_filesystem__as_a_non_root_user(string architecture)
    {
        // Emulated, the arm64 images start several times slower.
        var within = architecture == "amd64" ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(8);

        var migrated = await fixture.RunHardenedAsync($"migrator-{architecture}", "migrator", architecture, "--rm");
        var api = await fixture.RunHardenedAsync($"api-{architecture}", "api", architecture,
        [
            "-d", "-e", "Prism__Rag__Host__Roles=api", "-e", "Prism__Rag__PublicUrl=http://localhost:8080",
            "-e", "Prism__Rag__Security__KeyEncryptionKeyFile=/run/secrets/key_encryption_key", "-e", "Prism__Rag__Security__BootstrapTokenFile=/run/secrets/bootstrap_token",
            .. Plugins(),
        ]);
        var worker = await fixture.RunHardenedAsync($"worker-{architecture}", "worker", architecture,
        [
            "-d", "-e", "Prism__Rag__Host__Roles=ingestion", "-e", "Prism__Rag__Security__KeyEncryptionKeyFile=/run/secrets/key_encryption_key",
            .. Plugins(),
        ]);

        migrated.ExitCode.Should().Be(0, migrated.Output);
        api.ExitCode.Should().Be(0, api.Output);
        worker.ExitCode.Should().Be(0, worker.Output);
        (await fixture.HealthyAsync($"api-{architecture}", "PrismRag.Api.dll", within)).Should().BeTrue((await ComposeFixture.DockerAsync(["logs", "--tail", "40", fixture.Container($"api-{architecture}")])).Output);
        (await fixture.HealthyAsync($"worker-{architecture}", "PrismRag.Worker.dll", within)).Should().BeTrue((await ComposeFixture.DockerAsync(["logs", "--tail", "40", fixture.Container($"worker-{architecture}")])).Output);
        var users = await ComposeFixture.DockerAsync(["top", fixture.Container($"api-{architecture}"), "-o", "uid"]);
        users.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1).Should().OnlyContain(uid => uid == "1654", "the host runs as the image's non-root user");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task The_command_line_and_the_sandbox_executor__start__and_the_executor_runs_both_interpreters(string architecture)
    {
        var cli = await ComposeFixture.DockerAsync(["run", "--rm", "--platform", $"linux/{architecture}", "--read-only", "--cap-drop", "ALL", $"prismrag/cli:{fixture.Version}-{architecture}", "--version"]);
        var executor = await fixture.RunAsync($"executor-{architecture}", "-d", "--platform", $"linux/{architecture}", "--read-only", "--tmpfs", "/tmp", "--tmpfs", "/work", "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges:true", $"prismrag/sandbox-executor:{fixture.Version}-{architecture}");
        var deadline = TimeProvider.System.GetUtcNow() + (architecture == "amd64" ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5));
        CommandResult health;
        do
        {
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            health = await ComposeFixture.DockerAsync(["exec", fixture.Container($"executor-{architecture}"), "python3", "-c", "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8080/health', timeout=2)"]);
        }
        while (health.ExitCode != 0 && TimeProvider.System.GetUtcNow() < deadline);

        cli.ExitCode.Should().Be(0, cli.Output);
        cli.Output.Should().MatchRegex(@"\d+\.\d+\.\d+", "the command line prints its version");
        executor.ExitCode.Should().Be(0, executor.Output);
        health.ExitCode.Should().Be(0, health.Output);

        // Both interpreters the executor runs start in the hardened container (D-R1-39).
        var javascript = await ComposeFixture.DockerAsync(["exec", fixture.Container($"executor-{architecture}"), "node", "-e", "console.log(typeof fetch, 6 * 7)"]);
        javascript.ExitCode.Should().Be(0, javascript.Output);
        javascript.Output.Should().Contain("function 42", "Node.js starts with its built-in modules");
    }

    // The plugins a production host must be told to load: the providers of the ports it needs.
    private static string[] Plugins() =>
    [
        "-e", "Prism__Rag__Plugins__Load__Enabled__0=queue.postgres", "-e", "Prism__Rag__Plugins__Load__Enabled__1=search.postgres",
        "-e", "Prism__Rag__Plugins__Load__Enabled__2=storage.filesystem", "-e", "Prism__Rag__Plugins__Load__Enabled__3=secrets.dataprotection",
        "-e", "Prism__Rag__Plugins__Load__Enabled__4=workflowhost.inprocess", "-e", "Prism__Rag__Plugins__Load__Enabled__5=analysis.standard",
        "-e", "Prism__Rag__Plugins__Load__Enabled__6=parsing.text", "-e", "Prism__Rag__Plugins__Load__Enabled__7=chunking.builtin",
        "-e", "Prism__Rag__Plugins__SearchIndex__Provider=postgres", "-e", "Prism__Rag__Plugins__JobQueue__Provider=postgres",
        "-e", "Prism__Rag__Plugins__EventBus__Provider=postgres", "-e", "Prism__Rag__Plugins__Leases__Provider=postgres",
        "-e", "Prism__Rag__Plugins__BlobStore__Provider=filesystem", "-e", "Prism__Rag__Plugins__BlobStore__Options__Root=/tmp/blobs",
        "-e", "Prism__Rag__Plugins__SecretStore__Provider=dataprotection", "-e", "Prism__Rag__Plugins__WorkflowHost__Provider=inprocess",
        "-e", "Prism__Rag__Jobs__Queues__ingestion__Concurrency=1",
    ];

    private static string TrivyImage()
    {
        using var pins = JsonDocument.Parse(File.ReadAllText(Path.Combine(ComposeFixture.SolutionRoot(), "build", "tools.json")));
        return pins.RootElement.GetProperty("images").GetProperty("trivy").GetProperty("image").GetString()!;
    }
}
