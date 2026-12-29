using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>A Compose project of the deployment tier (T12.4): one of the profiles' files under <c>deploy/</c>, with the test's overlays, run under a
/// project name of its own against the images <c>./build.ps1 images</c> made, and taken down with its volumes when the test ends.</summary>
internal sealed class ComposeProject : IAsyncDisposable
{
    private readonly List<string> _files;
    private readonly Dictionary<string, string> _environment;

    private ComposeProject(string name, List<string> files, Dictionary<string, string> environment, string scratch)
    {
        Name = name;
        _files = files;
        _environment = environment;
        Scratch = scratch;
    }

    /// <summary>The project's name: its containers are <c>&lt;name&gt;-&lt;service&gt;-&lt;n&gt;</c>.</summary>
    public string Name { get; }

    /// <summary>A folder of the test's own, removed with the project: the secrets, overlays and plans.</summary>
    public string Scratch { get; }

    /// <summary>The image prefix and tag under test: <c>PRISM_STUDIO_IMAGE_PREFIX</c> and <c>PRISM_STUDIO_VERSION</c>, by default the target's
    /// <c>prism-studio</c> and <c>dev</c>.</summary>
    public static (string Prefix, string Version) Images =>
        (Environment.GetEnvironmentVariable("PRISM_STUDIO_IMAGE_PREFIX") is { Length: > 0 } prefix ? prefix : "prism-studio",
         Environment.GetEnvironmentVariable("PRISM_STUDIO_VERSION") is { Length: > 0 } version ? version : "dev");

    /// <summary>The product's folder, <c>products/Prism-Studio</c>.</summary>
    public static string ProductRoot { get; } = FindProductRoot();

    /// <summary>Makes a project of the given files (relative to the product's folder) and overlays (absolute), with a fresh set of secrets from
    /// <c>deploy/secrets.ps1</c> and the given variables. Fails, naming the target, when the images are not built.</summary>
    public static async Task<ComposeProject> CreateAsync(string prefix, IEnumerable<string> files, IReadOnlyDictionary<string, string>? variables, CancellationToken ct)
    {
        var (imagePrefix, version) = Images;
        foreach (var image in new[] { "prism-studio", "prism-studio-migrator" })
        {
            var (exit, _) = await RunAsync("docker", ["image", "inspect", $"{imagePrefix}/{image}:{version}", "--format", "{{.Id}}"], null, null, ct);
            exit.Should().Be(0, $"the image {imagePrefix}/{image}:{version} is built by ./build.ps1 images before the deployment tier runs");
        }

        var name = $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];
        var scratch = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "prism-studio-deploy", name)).FullName;
        var secrets = Path.Combine(scratch, "secrets");
        var (made, output) = await RunAsync("pwsh", ["-NoProfile", "-File", Path.Combine(ProductRoot, "deploy", "secrets.ps1"), "-Path", secrets, "-SecretsOnly"], ProductRoot, null, ct);
        made.Should().Be(0, output);
        var environment = new Dictionary<string, string>
        {
            ["COMPOSE_PROJECT_NAME"] = name,
            ["PRISM_STUDIO_IMAGE_PREFIX"] = imagePrefix,
            ["PRISM_STUDIO_VERSION"] = version,
            ["PRISM_STUDIO_SECRETS"] = secrets.Replace('\\', '/'),
        };
        foreach (var (key, value) in variables ?? new Dictionary<string, string>())
        {
            environment[key] = value;
        }

        return new ComposeProject(name, [.. files.Select(f => Path.IsPathRooted(f) ? f : Path.Combine(ProductRoot, f))], environment, scratch);
    }

    /// <summary>Adds an overlay the test wrote, for the commands that follow.</summary>
    public void AddFile(string path) => _files.Add(path);

    /// <summary>Sets a variable for the commands that follow (an upgrade's new version, a confirmation).</summary>
    public void Set(string key, string value) => _environment[key] = value;

    /// <summary>Runs <c>docker compose</c> with the project's files and variables.</summary>
    public Task<(int Exit, string Output)> ComposeAsync(CancellationToken ct, params string[] arguments) =>
        RunAsync("docker", ["compose", "-p", Name, .. _files.SelectMany(f => new[] { "-f", f }), .. arguments], ProductRoot, _environment, ct);

    /// <summary>Starts every service and waits for each to be healthy or completed; on failure, the services' logs are in the message.</summary>
    public async Task UpAsync(CancellationToken ct, params string[] services)
    {
        var (exit, output) = await ComposeAsync(ct, ["up", "-d", "--wait", "--wait-timeout", "300", .. services]);
        if (exit != 0)
        {
            var (_, logs) = await ComposeAsync(ct, "logs", "--no-color", "--tail", "80");
            exit.Should().Be(0, output + Environment.NewLine + logs);
        }
    }

    /// <summary>A service's log.</summary>
    public async Task<string> LogsAsync(string service, CancellationToken ct) => (await ComposeAsync(ct, "logs", "--no-color", service)).Output;

    /// <summary>Runs SQL in the project's database as the owner and returns what psql printed, unaligned and without headers.</summary>
    public async Task<string> SqlAsync(string sql, CancellationToken ct)
    {
        var (exit, output) = await ComposeAsync(ct, "exec", "-T", "db", "psql", "-U", "prism_owner", "-d", "prism", "-At", "-c", sql);
        exit.Should().Be(0, output);
        return output.Trim();
    }

    /// <summary>Runs a command of the docker CLI on one container of the project (<c>&lt;service&gt;-&lt;n&gt;</c>).</summary>
    public Task<(int Exit, string Output)> ContainerAsync(string command, string container, CancellationToken ct) =>
        RunAsync("docker", [command, $"{Name}-{container}"], null, null, ct);

    /// <summary>Waits until a container reports healthy.</summary>
    public async Task WaitHealthyAsync(string container, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
        var state = string.Empty;
        while (DateTimeOffset.UtcNow < deadline)
        {
            (_, state) = await RunAsync("docker", ["inspect", "--format", "{{.State.Health.Status}}", $"{Name}-{container}"], null, null, ct);
            if (state.Trim() == "healthy")
            {
                return;
            }

            await Task.Delay(1000, ct);
        }

        state.Trim().Should().Be("healthy", $"{Name}-{container} becomes healthy");
    }

    /// <summary>A free port on this machine, for a profile's published port.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Takes the project down with its volumes and removes the scratch folder.</summary>
    public async ValueTask DisposeAsync()
    {
        await ComposeAsync(CancellationToken.None, "down", "-v", "--remove-orphans", "--timeout", "5");
        try
        {
            Directory.Delete(Scratch, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Runs a program; its exit code and its output and error together.</summary>
    public static async Task<(int Exit, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, string? directory, IReadOnlyDictionary<string, string>? environment,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (directory is not null)
        {
            info.WorkingDirectory = directory;
        }

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[key] = value;
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await output + await error);
    }

    private static string FindProductRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The product's folder (Prism.Studio.slnx) is not above the tests.");
    }
}
