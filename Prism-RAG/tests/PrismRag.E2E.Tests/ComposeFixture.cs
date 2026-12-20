using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrismRag.E2E.Tests;

/// <summary>What a <c>docker</c> command printed, and how it ended.</summary>
/// <param name="ExitCode">Its exit code.</param>
/// <param name="Output">What it wrote, both streams.</param>
public sealed record CommandResult(int ExitCode, string Output);

/// <summary>
/// A profile of <c>deploy/compose</c> brought up with the images built from this source (built here when they are missing,
/// as <c>./build.ps1 images</c> builds them): in a folder of its own with fresh secrets, on a free port, under a project
/// name of its own, with the scripted model endpoint of this machine allowed as a provider. It is taken down with its
/// volumes afterwards. This one is the Minimal profile of <c>deploy/compose/minimal</c>; the Standard profile's fixture
/// derives from it.
/// </summary>
public class ComposeFixture : IAsyncLifetime
{
    /// <summary>The longest the profile may take to become healthy (the acceptance of WP-4.12).</summary>
    public static TimeSpan HealthyWithin { get; } = TimeSpan.FromSeconds(120);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-compose-");
    private ScriptedOpenAIEndpoint? _endpoint;

    public string Project { get; } = $"prismrag-e2e-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}";

    /// <summary>The image tag of the Prism-RAG images the profile starts with.</summary>
    public virtual string Version { get; } = Environment.GetEnvironmentVariable("PRISMRAG_VERSION") ?? "0.1.0";

    public int Port { get; } = FreePort();

    /// <summary>The bootstrap code the profile was given.</summary>
    public string BootstrapCode { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Where the tests reach the API.</summary>
    public virtual Uri Address => new($"http://localhost:{Port}/");

    /// <summary>The handler the tests' clients send with; null for the default one.</summary>
    public virtual HttpMessageHandler? CreateTransport() => null;

    public ScriptedOpenAIEndpoint Endpoint => _endpoint ?? throw new InvalidOperationException("The fixture was not started.");

    /// <summary>The base address of the scripted endpoint as the deployment's container reaches it.</summary>
    public virtual Uri EndpointFromContainer => new($"http://host.docker.internal:{Endpoint.Port}/v1");

    /// <summary>The administrator signed in for the tests, until a restart ends the session.</summary>
    public PrismRag.Client.PrismRagClient? Administrator { get; set; }

    /// <summary>How long the first <c>up --wait</c> took.</summary>
    public TimeSpan FirstStart { get; private set; }

    /// <summary>The folder of the profile under <c>deploy/compose</c>.</summary>
    protected virtual string Profile => "minimal";

    /// <summary>How long <c>up --wait</c> waits for every service to be healthy or done.</summary>
    protected virtual TimeSpan WaitFor => HealthyWithin;

    /// <summary>The images of the profile, and the projects they are built from.</summary>
    protected virtual IEnumerable<(string Image, string Project)> Images =>
    [
        ("api", "src/Hosts/PrismRag.Api/PrismRag.Api.csproj"),
        ("migrator", "src/Hosts/PrismRag.Migrator/PrismRag.Migrator.csproj"),
    ];

    /// <summary>
    /// The files of the profile's folder the deployment also reads, copied beside its Compose file, an example under its
    /// own name without <c>.example</c> (WP-8.11).
    /// </summary>
    protected virtual IReadOnlyList<string> ProfileFiles => [];

    /// <summary>The Compose files of the profile's folder laid over its Compose file, such as the proxy overlay.</summary>
    protected virtual IReadOnlyList<string> Overlays => [];

    /// <summary>
    /// Compose files of the source tree laid over the profile's, by their full path, such as the backup overlay of
    /// <c>deploy/backup</c> (WP-9.12); they come after the profile's overlays and before the tests' own file.
    /// </summary>
    protected virtual IReadOnlyList<string> ExtraFiles => [];

    /// <summary>The settings of the profile that its <c>.env</c> would hold.</summary>
    protected virtual IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>();

    /// <summary>The Compose file laid over the profile's for the tests: the scripted endpoint reached from the containers.</summary>
    protected virtual string TestOverride => """
        services:
          prismrag:
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
              PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
        """;

    public virtual async ValueTask InitializeAsync()
    {
        _endpoint = await ScriptedOpenAIEndpoint.StartAsync(CancellationToken.None);
        await EnsureImagesAsync();
        var root = SolutionRoot();
        var profile = Directory.CreateDirectory(Path.Combine(_folder.FullName, Profile));
        File.Copy(Path.Combine(root, "deploy", "compose", Profile, "compose.yaml"), Path.Combine(profile.FullName, "compose.yaml"));
        await File.WriteAllTextAsync(Path.Combine(profile.FullName, "compose.test.yaml"), TestOverride, CancellationToken.None);
        foreach (var file in ProfileFiles.Concat(Overlays))
        {
            var target = file.EndsWith(".example", StringComparison.Ordinal) ? file[..^".example".Length] : file;
            File.Copy(Path.Combine(root, "deploy", "compose", Profile, file), Path.Combine(profile.FullName, target));
        }

        var secrets = Directory.CreateDirectory(Path.Combine(_folder.FullName, "secrets"));
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "postgres_password"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)), CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "key_encryption_key"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "bootstrap_token"), BootstrapCode, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "s3_secret_key"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)), CancellationToken.None);

        var started = Stopwatch.StartNew();
        var up = await UpAsync();
        FirstStart = started.Elapsed;
        if (up.ExitCode != 0)
        {
            throw new InvalidOperationException($"The profile did not come up: {up.Output}\n{(await ComposeAsync("logs", "--no-color", "--tail", "60")).Output}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        Administrator?.Dispose();
        await ComposeAsync("--profile", "*", "down", "-v", "--remove-orphans");
        if (_endpoint is not null)
        {
            await _endpoint.DisposeAsync();
        }

        _folder.Delete(recursive: true);
    }

    /// <summary>Brings the profile up and waits until every service is healthy or done.</summary>
    public Task<CommandResult> UpAsync() =>
        ComposeAsync("up", "-d", "--wait", "--wait-timeout", ((int)WaitFor.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Runs <c>docker compose</c> on the profile with its settings.</summary>
    public Task<CommandResult> ComposeAsync(params string[] arguments)
    {
        var profile = Path.Combine(_folder.FullName, Profile);
        string[] compose = ["compose", "-p", Project, "-f", Path.Combine(profile, "compose.yaml"), .. Overlays.SelectMany(overlay => new[] { "-f", Path.Combine(profile, overlay) }), .. ExtraFiles.SelectMany(file => new[] { "-f", file }), "-f", Path.Combine(profile, "compose.test.yaml"), .. arguments];
        var settings = new Dictionary<string, string>(Settings)
        {
            ["PRISMRAG_VERSION"] = Version,
            ["PRISMRAG_HTTP_PORT"] = Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PRISMRAG_PUBLIC_URL"] = Address.ToString().TrimEnd('/'),
            ["PRISMRAG_ALLOW_PLAIN_HTTP"] = Address.Scheme == Uri.UriSchemeHttp ? "true" : "false",
        };
        return DockerAsync(compose, settings);
    }

    /// <summary>The id of a service's container.</summary>
    public async Task<string> ContainerAsync(string service) => (await ComposeAsync("ps", "-a", "-q", service)).Output.Trim();

    /// <summary>The state of a service's container, as <c>docker inspect</c> gives it.</summary>
    public async Task<JsonElement> InspectAsync(string service)
    {
        var inspected = await DockerAsync(["inspect", await ContainerAsync(service)]);
        return JsonDocument.Parse(inspected.Output).RootElement[0].Clone();
    }

    /// <summary>
    /// Runs <c>docker</c> and waits for it, at most <paramref name="within"/> (twenty minutes when it is not given). A
    /// command that takes longer is stopped and fails with what it wrote: one that never ends, such as a crashed program
    /// under emulation, then costs its own test and not the whole job (D-R1-82).
    /// </summary>
    public static async Task<CommandResult> DockerAsync(IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment = null, TimeSpan? within = null)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        var limit = within ?? TimeSpan.FromMinutes(20);
        using var expiry = new CancellationTokenSource(limit);
        try
        {
            await process.WaitForExitAsync(expiry.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return new CommandResult(-1, $"docker {string.Join(' ', start.ArgumentList.Take(4))} … did not end within {limit}. {await output}{await error}");
        }

        return new CommandResult(process.ExitCode, await output + await error);
    }

    public static string SolutionRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found above the test assembly.");
    }

    // The images of this version, built from this source when they are missing.
    private async Task EnsureImagesAsync()
    {
        foreach (var (image, project) in Images)
        {
            if ((await DockerAsync(["image", "inspect", $"prismrag/{image}:{Version}"])).ExitCode == 0)
            {
                continue;
            }

            // The sandbox executor's image adds the interpreters to the runtime, so the build target makes it from its Dockerfile.
            var start = new ProcessStartInfo(project.EndsWith(".csproj", StringComparison.Ordinal) ? "dotnet" : "pwsh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = SolutionRoot() };
            string[] arguments = project.EndsWith(".csproj", StringComparison.Ordinal)
                ? ["publish", project, "-c", "Release", "-t:PublishContainer", "-p:ContainerRuntimeIdentifier=linux-x64", "-p:UseAppHost=false", $"-p:ContainerImageTags={Version}"]
                : ["-NoProfile", "-File", "build.ps1", "images", "-Project", project];
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var publish = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start.");
            var error = publish.StandardError.ReadToEndAsync();
            var output = await publish.StandardOutput.ReadToEndAsync() + await error;
            await publish.WaitForExitAsync();
            if (publish.ExitCode != 0)
            {
                throw new InvalidOperationException($"The image prismrag/{image} could not be built: {output}");
            }
        }
    }

    protected static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
